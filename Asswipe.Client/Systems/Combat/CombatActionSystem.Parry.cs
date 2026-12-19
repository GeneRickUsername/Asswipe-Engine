using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>What the last parry did (tests, debug).</summary>
public readonly record struct ParryReport(Entity Attacker, Entity Defender, bool Parried, float Quality, float Impulse, float Peak,
    Vector3 Kick, float Recovery, ZoneKind AttackerZone, ZoneKind DefenderZone, ClashResult Clash);

/// <summary>
/// The parry: what happens when a blow meets a guard that is up. It is automatic: the procedural block
/// (CombatActionSystem.Defense) has already put the guarding limb or weapon into the blow's line, so contact only has to
/// say how well it went. There is no bind and no frozen pair of fighters.
///
/// <list type="number">
/// <item><b>Quality</b> (0..1): the guard's timing (<see cref="ParryMath.Timing"/>: meeting the blow on its way in is a parry,
/// a guard that was up and still is an early block), the placement (on the guarding limb or weapon, or past it) and the two
/// fighters' strengths. From <see cref="ParryMath.ParryThreshold"/> up it is a parry; below, a soft block that lets some of
/// the blow through.</item>
/// <item><b>One velocity kick</b> (<see cref="ParryMath.Exchange"/>): a partly elastic exchange of the two effective masses at
/// the closing speed, scaled by the quality. It goes into the attacker's weapon only (the way the block pose says, with a
/// little back along the blow), sized so the tip is never displaced more than <see cref="ParryMaxPeak"/>: a knock, not a
/// throw. The weapon's second-order spring (WeaponDynamicsSystem) does the rest. It overshoots a little and comes home at
/// its own pace, and until it is home that fighter can't start a blow.</item>
/// <item><b>The clash</b> (<see cref="ClashMath"/>): zone against zone, both ways. An edge on an edge nicks both, an edge on a
/// forearm cuts it, a fist on an edge is cut, a fist on a fist bruises both, with a little natural armor against a bludgeon.
/// Weapons are indestructible for now: their wear is worked out and tallied (<see cref="WearTally"/>), not applied.</item>
/// <item><b>The riposte</b> (CombatActionSystem.Counter): the defender's window is the attacker's recovery time plus a grace.</item>
/// </list>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>How far up (0..1) a blocking forearm or shin must be to take a blow that meets it on its way.</summary>
    public float BlockMeetRaise = 0.1f;
    /// <summary>How much more a shin holds than a forearm.</summary>
    public float ShinHoldScale = 1.5f;
    /// <summary>Restitution of a parry (low: a knock, not a bounce), the size of its kick, and the most the attacker's tip
    /// is displaced by it (m).</summary>
    public float ParryRestitution = 0.2f;
    public float ParryKickScale = 1.5f;
    public float ParryMaxPeak = 0.4f;
    /// <summary>Share of the parry's push the guarding weapon takes (its own recoil).</summary>
    public float ParryDefenderShare = 0.4f;
    /// <summary>Overall scale of the damage a clash does to the flesh of either side (tuning).</summary>
    public float ClashDamageScale = 0.35f;
    /// <summary>Share of a parried blow that still reaches a forearm that parried bare (the rest is turned).</summary>
    public float ParryGlance = 0.35f;

    /// <summary>Last parry or soft block (tests, debug), and how many there have been.</summary>
    public ParryReport LastParry { get; private set; }
    public int ParryCount { get; private set; }
    /// <summary>The guard's weight and velocity at the last parry's contact, whether it was intercepting, and how long the signal said was left (tests, debug).</summary>
    public (float Weight, float Velocity, bool Intercepting, float SignalLeft) LastParryTiming { get; private set; }
    /// <summary>Wear the clashes worked out for the weapons' zones, by weapon id. Items are indestructible for now, so
    /// nothing is applied: this is what would be.</summary>
    public readonly Dictionary<string, float> WearTally = new(StringComparer.Ordinal);

    /// <summary>Raised for every parry between networked fighters: the digest a client sends the server to check
    /// (<see cref="ParryContactMessage"/>).</summary>
    public event Action<ParryContactMessage>? ParryReported;
    private uint _parrySequence;

    private readonly Dictionary<string, Entity> _clashBones = new(StringComparer.Ordinal);
    private bool _sendingParryEvent;
    /// <summary>The blow being resolved met the defender's wielded blade (not just the body or arm).</summary>
    private bool _bladeContact;
    private readonly List<int> _recoveryPool = new();

    /// <summary>The weapon's spring profile for this fighter's arm.</summary>
    public WeaponSpringProfile SpringOf(Entity e, CombatWeaponPrototype w, AttackLimb limb) =>
        WeaponSpringProfile.Of(w, LimbConditionComponent.StrengthOf(e, LimbOf(limb)) * MathF.Sqrt(AttributesComponent.StrengthOf(e)));

    /// <summary>How far the weapon (or fist) a fighter strikes with on <paramref name="limb"/>'s side is off its pose (world, m).</summary>
    public Vector3 WeaponOffsetOf(Entity e, AttackLimb limb) => _dynamics.OffsetOf(e, LeftLimb(limb));

    /// <summary>The weapon on <paramref name="e"/>'s <paramref name="left"/> hand is back on its line.</summary>
    public bool WeaponOnLine(Entity e, bool left) => _dynamics.OnLine(e, left);

    /// <summary>How fast the weapon on <paramref name="left"/>'s side is moving off its pose (m/s; tests, debug).</summary>
    public Vector3 WeaponVelocityOf(Entity e, bool left) => _dynamics.VelocityOf(e, left);

    /// <summary>
    /// A blow met a guard: returns false when the guard does not cover it (the hit lands as usual), true when the parry (or the
    /// soft block) settled it.
    /// </summary>
    private bool TryParry(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, in CharacterRayHit hit,
        DamageInput input, Vector3D<double> tip)
    {
        if (w.Kind is WeaponKind.Firearm or WeaponKind.Bow) return false;
        Entity target = hit.Target;
        if (!target.Has<CombatActionComponent>() || !target.Has<TransformComponent>()) return false;
        var defender = _damage.DefenderOf(target, out var guard, hit.Point.ToFloat());
        if (guard == null) return false;
        var outcome = DefenseRules.Resolve(defender, input, hit.Collider.Zone, out var detail);
        // Bare-handed, the arms are the guard: a blow that meets a guarding arm from the front is on the guard even when it
        // lands outside the guard zone's box (the fists cover the face, above the mid zone).
        bool onArm = IsArm(hit.Bone);
        bool frontal = Vector3.Dot(-input.Direction, defender.Facing) > MathF.Cos(guard.GuardArcDegrees * 0.5f * MathF.PI / 180f);
        // The raised forearms also cover what is right behind them (head, neck, upper chest).
        bool behindArms = hit.Bone is "head" or "neck" or "chest";
        if (outcome == DefenseOutcome.None && defender.Blocking && (onArm || behindArms) && frontal) outcome = DefenseOutcome.Blocked;
        ref readonly var ta = ref target.Get<CombatActionComponent>();
        // The procedural block meets the blow out in front, often before the limb has finished coming up: a forearm (or shin)
        // already on its way into the blow's line takes it once it is part way there. Mid-move only the free limb on its
        // own side.
        bool midMove = ta.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        bool limbOut = midMove && DefenseBlocks(ta) && ta.DefendWeight >= BlockMeetRaise && IsLeftBone(hit.Bone) == ta.DefendSide > 0f;
        bool meeting = (ta.Blocking && ta.GuardRaise >= BlockMeetRaise) || limbOut;
        bool armedBlade = DefenderGuard(target) is { } gw0 && gw0.Kind != WeaponKind.Unarmed;
        bool checkedLeg = ta.Defense == AutoDefense.Check && meeting && IsLeg(hit.Bone);
        bool intercepted = ta.Defense == AutoDefense.Intercept && meeting && onArm && frontal;
        if (outcome == DefenseOutcome.None && (checkedLeg || intercepted || (_bladeContact && armedBlade))) outcome = DefenseOutcome.Blocked;
        // The attack/defense roll made at launch decides the exchange: a blow that won the roll gets through the guard (unless
        // the blades physically cross), one that lost it meets a guard that is up.
        if (a.StrikeRolled && a.StrikeDefender == target)
        {
            if (a.StrikeLands && !_bladeContact) return false;
            if (!a.StrikeLands && outcome == DefenseOutcome.None && defender.Blocking) outcome = DefenseOutcome.Blocked;
        }
        if (outcome is not (DefenseOutcome.Blocked or DefenseOutcome.Parried or DefenseOutcome.GuardBroken)) return false;

        Vector3 dir = input.Direction;
        var tt = target.Get<TransformComponent>();
        Vector3 up = Up(tt), left = Vector3.Cross(up, Facing(tt));

        SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
        // The guarding arm nearest the blow.
        string armName = string.Empty;
        double nearest = double.MaxValue;
        foreach (var name in new[] { "forearm.L", "forearm.R" })
        {
            if (!_clashBones.TryGetValue(name, out var b) || !SkeletonHierarchy.IsAlive(b)) continue;
            double d = (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - hit.Point).Length;
            if (d < nearest) { nearest = d; armName = name; }
        }

        // ---- who parries with what
        var guardW = DefenderGuard(target);
        bool armed = guardW != null && guardW.Kind != WeaponKind.Unarmed;
        // A weapon in the guarding hand is out in front of that arm: a blow that meets the arm there has met the weapon first.
        var guardNode = BlockNodeOf(target, ta);
        bool weaponArmLeft = guardNode != null ? LeftLimb(guardNode.Limb) : IsLeftBone(hit.Bone);
        bool onWeaponArm = armed && onArm && !checkedLeg && IsLeftBone(hit.Bone) == weaponArmLeft && (ta.Defense == AutoDefense.Intercept || ta.Blocking || _bladeContact);
        bool onWeapon = armed && (detail.Rail != null || onWeaponArm) && !checkedLeg;
        bool defenderFlesh = !onWeapon;
        ZoneKind aZone = WeaponZones.StrikeZone(w, atk);
        ZoneMaterial aMat = w.Kind == WeaponKind.Unarmed ? ZoneMaterial.Flesh : WeaponZones.MaterialOf(w, aZone);
        ZoneKind dZone = defenderFlesh ? ZoneKind.Bludgeon : WeaponZones.ParryZone(guardW);
        ZoneMaterial dMat = defenderFlesh ? ZoneMaterial.Flesh : WeaponZones.MaterialOf(guardW, dZone);
        string guardBone = checkedLeg ? hit.Bone
            : onWeapon ? (weaponArmLeft ? "hand.L" : "hand.R")
            : armName;

        // ---- quality: timing, placement, strength
        // A guarding limb on its way into the blow's line is an intercept; one that is just up (a guard held, a blow with no
        // windup to read) is only a block; one that is not in the way yet is too late, and the blow lands.
        bool intercepting = DefenseBlocks(ta) && ta.DefendWeight >= BlockMeetRaise;
        float weight = intercepting ? ta.DefendWeight : ta.GuardRaise;
        float velocity = intercepting ? ta.DefendVelocity : 0f;
        float timing = ParryMath.Timing(weight, velocity, BlockMeetRaise);
        LastParryTiming = (weight, velocity, intercepting, ta.SignalEta - ta.SignalAge);
        // Blades that cross are in contact whatever either was doing: the weapons meet, and who is the faster and stronger decides.
        if (_bladeContact) timing = MathF.Max(timing, 0.8f);
        else if (timing <= 0f || (!intercepting && !(ta.Blocking && ta.GuardRaise >= BlockMeetRaise))) return false;
        float placement = detail.Rail != null || (onArm && frontal) || checkedLeg ? 1f : 0.8f;
        float attack = AttributesComponent.StrengthOf(e) * atk.Power * LimbConditionComponent.StrengthOf(e, LimbOf(atk.Limb)) * (a.HeavyAttack ? HeavyPowerScale : 1f);
        Limb holdLimb = checkedLeg ? (IsLeftBone(hit.Bone) ? Limb.LegL : Limb.LegR) : (guardBone.EndsWith(".L", StringComparison.Ordinal) ? Limb.ArmL : Limb.ArmR);
        float hold = AttributesComponent.StrengthOf(target) * MathF.Max(0.01f, guard.GuardPower) * LimbConditionComponent.StrengthOf(target, holdLimb)
                     * (checkedLeg ? ShinHoldScale : 1f);
        float quality = timing * placement * ParryMath.StrengthFactor(attack, hold);

        // ---- the exchange
        float closing = MathF.Max(0.5f, input.VelocityMps);
        float defenderMass = onWeapon ? guardW!.MassKg + 1.5f : MathF.Max(1.5f, MassOf(target) * 0.04f);
        float across = Vector3.Dot((hit.Point - tt.Position).ToFloat(), left);
        float sideSign = MathF.Abs(across) > 0.05f ? MathF.Sign(across) : ta.DefendSide != 0f ? MathF.Sign(ta.DefendSide) : 1f;
        var node = BlockNodeOf(target, ta);
        float height = Vector3.Dot((hit.Point - tt.Position).ToFloat(), up);
        var hint = node?.Deflect ?? BlockMath.BandOf(height, LegBlockHeight, HighBlockHeight) switch
        {
            AttackHeight.High => ParryDeflect.Up,
            AttackHeight.Low => ParryDeflect.Down,
            _ => ParryDeflect.Aside,
        };
        Vector3 kickDir = ParryMath.KickDirection(hint, dir, left * sideSign, up);
        bool atkLeft = LeftLimb(atk.Limb);
        var atkSpring = SpringOf(e, w, atk.Limb);
        bool defLeft = guardBone.EndsWith(".L", StringComparison.Ordinal);
        var defSpring = guardW != null
            ? WeaponSpringProfile.Of(guardW, LimbConditionComponent.StrengthOf(target, holdLimb))
            : new WeaponSpringProfile(6f, 0.7f, 0f);
        var ex = ParryMath.Exchange(input.MassKg, defenderMass, closing, quality, kickDir, atkSpring, defSpring, ParryRestitution,
            ParryKickScale, ParryMaxPeak, ParryDefenderShare);

        // A parry meets in a bounce (there is no bind and no contest): the masses and closing speed decide the kicks.
        // Blocked (on a weapon or an arm): the blow is cut short at once and the attacker goes to recovery (until its blade is back).
        if (a.State == CombatActionState.Active)
        {
            a.ChainQueued = a.QueuedStart = false;
            // To any recovery pose of the weapon's combat graph (drawn from the shared random), else the move's own recovery.
            w.ResolveGraph();
            _recoveryPool.Clear();
            for (int i = 0; i < w.PoseGraph.Count; i++) if (w.PoseGraph[i].Stage == PoseStage.Recovery) _recoveryPool.Add(i);
            float recoverFor = MathF.Max(AttackChain.Timing(atk).Recovery, 0.3f);
            if (_recoveryPool.Count > 0 && a.PoseTo >= 0)
            {
                EnsureSeed(e, ref a);
                int pick = _recoveryPool[a.Random.Range(_recoveryPool.Count)];
                var from = Node(w, a.PoseTo);
                if (from != null) recoverFor = MathF.Max(0.1f, CombatWeaponPrototype.EdgeTime(from, w.PoseGraph[pick], ModifiersOf(e).Speed));
                a.PoseFrom = a.PoseTo;
                a.PoseTo = pick;
            }
            Enter(ref a, CombatActionState.Recovery, recoverFor);
        }
        // A good parry on the defender's weapon sends the attacker's weapon back along the normal of the blade at the hit.
        Vector3 atkKick = ex.AttackerKick;
        if (ex.Parried && onWeapon && TryBladeSegment(target, out var bladeA, out var bladeB, out _, out _))
            atkKick = BladeNormal(bladeA, bladeB, dir) * atkKick.Length();
        _dynamics.Kick(e, atkLeft, atkSpring, atkKick);
        _dynamics.Kick(target, defLeft, defSpring, ex.DefenderKick);
        float recovery = _dynamics.TimeToLine(e, atkLeft);

        // ---- the clash: what each zone does to the other
        var clash = ClashMath.Resolve(aZone, aMat, WeaponZones.SharpnessOf(w, aZone), dZone, dMat, WeaponZones.SharpnessOf(guardW, dZone), ex.Impulse);
        if (clash.AttackerWear > 0f) AddWear(w.ID, clash.AttackerWear);
        if (clash.DefenderWear > 0f && guardW != null) AddWear(guardW.ID, clash.DefenderWear);
        float fleshOnDefender = (clash.DefenderCut + clash.DefenderBlunt) * ClashDamageScale;
        if (clash.DefenderFlesh && fleshOnDefender > 0.01f && !string.IsNullOrEmpty(guardBone))
        {
            var onForearm = input;
            onForearm.BaseDamage = fleshOnDefender;
            onForearm.IgnoreGuard = true;
            onForearm.Contact = true;
            _damage.Strike(target, guardBone, onForearm, dir, out _, e);
        }
        float fleshOnAttacker = (clash.AttackerCut + clash.AttackerBlunt) * ClashDamageScale;
        if (clash.AttackerFlesh && fleshOnAttacker > 0.01f)
        {
            bool cuts = ClashMath.Cuts(dZone);
            var back = cuts
                ? DamageInput.Melee(guardW?.DamageType ?? DamageType.Blade, guardW?.MassKg ?? 1f, closing, fleshOnAttacker, WeaponZones.SharpnessOf(guardW, dZone))
                : DamageInput.Melee(DamageType.Blunt, defenderMass, closing, fleshOnAttacker);
            back.IgnoreGuard = true;
            back.Contact = true;
            back = back.WithDirection(-dir);
            _damage.Strike(e, EffectorBone(atk.Limb), back, -dir, out _, target);
        }
        // A soft block lets some of the blow through to where it was going.
        if (ex.Through > 0.01f)
        {
            var through = input;
            through.BaseDamage *= ex.Through;
            through.IgnoreGuard = true;
            through.Contact = IsArm(hit.Bone);
            _damage.ApplyHit(hit, through, e);
        }

        // The parry turns the blow, it doesn't throw anyone: the guard's balance feels a little of it.
        _balance.Push(target, dir * (input.Momentum * 0.12f * ex.Quality / MathF.Max(20f, MassOf(target))));

        // The riposte, and AI and the rest of the game hearing about it.
        BlockedBy(e, target, guardBone, recovery);
        _sendingParryEvent = true;
        var ev = new HitDefendedEvent(target, e, hit.Bone, ex.Parried ? DefenseOutcome.Parried : DefenseOutcome.Blocked, input.Type, ex.Impulse);
        EventBus.Send(ref ev);
        _sendingParryEvent = false;

        if (ParryReported != null && e.Has<NetworkIdComponent>() && target.Has<NetworkIdComponent>())
        {
            ParryReported(new ParryContactMessage
            {
                Sequence = ++_parrySequence,
                AttackerNetId = e.Get<NetworkIdComponent>().NetId.Id,
                DefenderNetId = target.Get<NetworkIdComponent>().NetId.Id,
                AttackerWeapon = w.ID, DefenderWeapon = guardW?.ID ?? string.Empty,
                AttackerZone = (byte)aZone, DefenderZone = (byte)dZone,
                Parried = ex.Parried, Quality = ex.Quality, Impulse = ex.Impulse, ClosingSpeed = closing,
                AttackerMass = input.MassKg, DefenderMass = defenderMass, Peak = ex.Peak,
            });
        }
        LastParry = new ParryReport(e, target, ex.Parried, ex.Quality, ex.Impulse, ex.Peak, ex.AttackerKick, recovery, aZone, dZone, clash);
        ParryCount++;
        LastBlockSpeeds = (closing, 0f);
        return true;
    }

    /// <summary>The bounce of a blade that won its strength clash (a share of the kick), and how much each point of the roll's
    /// margin adds to the loser's kick.</summary>

    /// <summary>How far past the hand a guarding fighter's weapon blade reaches (m): 0 when bare-handed or the weapon has no
    /// melee blade. The guard puts the middle of this on the blow, not the hand.</summary>
    public float GuardBladeLength(Entity e) =>
        DefenderGuard(e) is { } g && g.Kind != WeaponKind.Unarmed ? MeleeLengthOf(g) : 0f;

    /// <summary>
    /// The wielded weapon's blade in the world, where it was drawn this frame: from the grip socket to the tip (the Edge
    /// socket), with the radius of its block rails (a capsule). False for bare hands, holstered weapons and anything with no
    /// melee tip.
    /// </summary>
    /// <summary>The normal of a blade (grip to tip) at a hit by a blow travelling along <paramref name="blow"/>: the part of the
    /// way back the blow came that is square to the blade, so the weapon that struck it is thrown off its flat.</summary>
    public static Vector3 BladeNormal(Vector3 grip, Vector3 tip, Vector3 blow)
    {
        Vector3 axis = tip - grip;
        axis = axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : Vector3.UnitY;
        Vector3 back = -blow;
        Vector3 n = back - axis * Vector3.Dot(back, axis);
        return n.LengthSquared() > 1e-6f ? Vector3.Normalize(n) : (back.LengthSquared() > 1e-8f ? Vector3.Normalize(back) : Vector3.UnitZ);
    }

    /// <summary>Gives the drawn blade its physics body (every tick): the knock and the bounce are the engine's.</summary>
    private void FeedWeaponBody(Entity e, CombatWeaponPrototype? w)
    {
        if (w == null || w.Kind == WeaponKind.Unarmed || !TryBladeSegment(e, out _, out var tip, out float radius, out bool left)) return;
        _dynamics.SetTip(e, left, WeaponSpringProfile.Of(w, 1f), tip, w.MassKg, radius);
    }

    public bool TryBladeSegment(Entity e, out Vector3 grip, out Vector3 tip, out float radius, out bool left)
    {
        grip = tip = default; radius = 0.04f; left = false;
        foreach (var p in _heldWeapons.Placed(e))
        {
            if (p.Where != HeldWeaponViewSystem.Where.InHand) continue;
            var def = Proto.TryIndex<WeaponDefinitionPrototype>(p.Weapon);
            if (def?.MeleeTip() is not { } end) continue;
            Vector3 g = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
            grip = p.ToWorld(g);
            tip = p.ToWorld(end);
            // The weapon's own hit shape (its cutting edge) sets the radius; without one, the largest block rail.
            var edge = def.HitShapes.FirstOrDefault(h => !h.IsPoint);
            if (edge != null) radius = MathF.Max(0.02f, edge.Radius);
            else if (def.BlockRails.Count > 0) radius = MathF.Max(0.02f, def.BlockRails.Max(r => r.Radius));
            left = string.Equals(HandsComponent.HandBoneOf(e, def.HandBone), "hand.L", StringComparison.Ordinal);
            return (tip - grip).LengthSquared() > 1e-4f;
        }
        return false;
    }

    /// <summary>One hit shape of the drawn weapon in the world: a sphere (A == B) or a capsule from A to B.</summary>
    public readonly record struct WorldHitShape(string Name, Vector3 A, Vector3 B, float Radius, DamageType Damage, bool Left);

    /// <summary>
    /// The wielded weapon's hit shapes (<see cref="WeaponDefinitionPrototype.HitShapes"/>) where the weapon is drawn this
    /// frame. Empty for bare hands, holstered weapons and weapons without hit shapes.
    /// </summary>
    public List<WorldHitShape> HitShapesOf(Entity e)
    {
        var shapes = new List<WorldHitShape>();
        foreach (var p in _heldWeapons.Placed(e))
        {
            if (p.Where != HeldWeaponViewSystem.Where.InHand) continue;
            var def = Proto.TryIndex<WeaponDefinitionPrototype>(p.Weapon);
            if (def == null || def.HitShapes.Count == 0) continue;
            bool left = string.Equals(HandsComponent.HandBoneOf(e, def.HandBone), "hand.L", StringComparison.Ordinal);
            foreach (var h in def.HitShapes)
            {
                if (def.FindSocket(h.From) is not { } from) continue;
                var a = p.ToWorld(from.Position);
                var b = a;
                if (!h.IsPoint)
                {
                    if (def.FindSocket(h.To) is not { } to) continue;
                    b = p.ToWorld(to.Position);
                }
                shapes.Add(new WorldHitShape(h.Name, a, b, h.Radius, h.Damage, left));
            }
            break;
        }
        return shapes;
    }

    /// <summary>Extra reach (m) around a guarding weapon's blade within which a sweep counts as having met it.</summary>
    public float BladeContactSlack = 0.03f;

    /// <summary>
    /// The sweep from <paramref name="from"/> to <paramref name="to"/> against the blade (hand out along the forearm, the
    /// weapon's length) of any guarding defender: where it crosses first, before <paramref name="beforeDistance"/> along the
    /// sweep, is a hit on that defender's weapon hand, so the parry sees the weapon met and not just the body behind it.
    /// </summary>
    private bool TryBladeContact(Entity e, Vector3D<double> from, Vector3D<double> to, float radius, float beforeDistance, out CharacterRayHit best)
    {
        best = default;
        float bestAlong = beforeDistance;
        bool found = false;
        Vector3 p0 = from.ToFloat(), p1 = to.ToFloat();
        foreach (var target in _entities)
        {
            if (target == e || !SkeletonHierarchy.IsAlive(target) || !target.Has<CombatActionComponent>()) continue;
            ref readonly var ta = ref target.Get<CombatActionComponent>();
            // Any wielded blade is solid: a guard's, and one mid-swing or at rest in the hand (two swords meeting phase through
            // each other otherwise).
            var guardW = DefenderGuard(target);
            if (guardW == null || guardW.Kind == WeaponKind.Unarmed) continue;
            float length = MeleeLengthOf(guardW);
            if (length <= 0.05f) continue;
            string handName;
            Vector3 q0, q1;
            float reach = radius;
            if (TryBladeSegment(target, out var gripAt, out var tipAt, out var bladeRadius, out bool bladeLeft))
            {
                q0 = gripAt; q1 = tipAt; reach = MathF.Max(radius, bladeRadius);
                handName = bladeLeft ? "hand.L" : "hand.R";
                SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
            }
            else
            {
                // No drawn model yet: the blade is taken along the forearm from the hand.
                var node = BlockNodeOf(target, ta);
                var held = CurrentWeapon(target);
                bool left = node != null ? LeftLimb(node.Limb) : held != null && CurrentAttack(held, ta) is { } swing ? LeftLimb(swing.Limb) : false;
                SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
                handName = left ? "hand.L" : "hand.R";
                string armName = left ? "forearm.L" : "forearm.R";
                if (!_clashBones.TryGetValue(handName, out var hand) || !_clashBones.TryGetValue(armName, out var fore)
                    || !SkeletonHierarchy.IsAlive(hand) || !SkeletonHierarchy.IsAlive(fore)) continue;
                Vector3 h = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation().ToFloat();
                Vector3 f = SkeletonHierarchy.ComputeWorldMatrix(fore).GetTranslation().ToFloat();
                Vector3 along = h - f;
                if (along.LengthSquared() < 1e-6f) continue;
                q0 = h; q1 = h + Vector3.Normalize(along) * length;
            }
            BlockMath.ClosestPoints(p0, p1, q0, q1, out var onSweep, out var onBlade);
            float distance = (onSweep - p0).Length();
            bool crossed = (onSweep - onBlade).Length() <= reach + radius + BladeContactSlack;
            // The whole attacker's blade counts, not just its tip's path: two blades cross anywhere along their length.
            if (!crossed && TryBladeSegment(e, out var ownGrip, out var ownTip, out float ownRadius, out _))
            {
                BlockMath.ClosestPoints(ownGrip, ownTip, q0, q1, out var onOwn, out var onOther);
                if ((onOwn - onOther).Length() <= reach + ownRadius + BladeContactSlack) { crossed = true; onBlade = onOther; distance = 0f; }
            }
            if (!crossed) continue;
            if (distance >= bestAlong) continue;
            var def = _damage.ProfileOf(target)?.Find(handName);
            if (def == null) continue;
            Vector3 normal = Vector3.Normalize(p0 - p1 + new Vector3(1e-4f));
            best = new CharacterRayHit(target, handName, def, onBlade.ToDouble(), normal, distance);
            bestAlong = distance;
            found = true;
        }
        return found;
    }

    /// <summary>Last blow's speed into a guard and the speed left of it (tests, debug).</summary>
    public (float In, float Out) LastBlockSpeeds { get; private set; }

    private void AddWear(string weapon, float wear)
    {
        WearTally.TryGetValue(weapon, out float w);
        WearTally[weapon] = w + wear;
    }
}

using Asswipe.Shared.Events.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The parry: what happens when a blow meets a guard that is up. It is automatic: the procedural block
/// (DefenseSystem) has already put the guarding limb or weapon into the blow's line, so contact only has to
/// say how well it went. Two that meet too slowly to bounce apart may bind instead (<see cref="SurfacesMetEvent"/>, BindSystem).
///
/// <list type="number">
/// <item><b>Quality</b> (0..1): the guard's timing (<see cref="ParryMath.Timing"/>: meeting the blow on its way in is a parry,
/// a guard that was up and still is an early block), the placement (on the guarding limb or weapon, or past it) and the two
/// fighters' strengths. From <see cref="ParryMath.ParryThreshold"/> up it is a parry; below, a soft block that lets some of
/// the blow through.</item>
/// <item><b>One velocity kick</b> (<see cref="ParryMath.Exchange"/>): a partly elastic exchange of the two effective masses at
/// the closing speed, scaled by the quality. It goes into the attacker's weapon only (the way the block pose says, with a
/// little back along the blow), sized so the tip is never displaced more than <see cref="ParryConfigComponent.ParryMaxPeak"/>: a knock, not a
/// throw. The weapon's second-order spring (WeaponDynamicsSystem) does the rest. It overshoots a little and comes home at
/// its own pace, and until it is home that fighter can't start a blow.</item>
/// <item><b>The clash</b> (<see cref="ClashMath"/>): zone against zone, both ways. An edge on an edge nicks both, an edge on a
/// forearm cuts it, a fist on an edge is cut, a fist on a fist bruises both, with a little natural armor against a bludgeon.
/// Weapons are indestructible for now: their wear is worked out and tallied (<see cref="WearTally"/>), not applied.</item>
/// <item><b>The riposte</b> (CounterSystem): the defender's window is the attacker's recovery time plus a grace.</item>
/// </list>
/// Tuned by <see cref="ParryConfigComponent"/>.
/// </summary>
public sealed class ParrySystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BlockSystem _blocks = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WeaponDynamicsSystem _dynamics = default!;
    [Dependency] private BalanceSystem _balance = default!;
    [Dependency] private RiposteSystem _riposte = default!;
    [Dependency] private BladeContactSystem _contact = default!;

    public static ParryConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<ParryConfigComponent>() ? e.Get<ParryConfigComponent>() : new ParryConfigComponent();

    /// <summary>Last parry or soft block (tests, debug), and how many there have been.</summary>
    public ParryReport LastParry { get; private set; }
    public int ParryCount { get; private set; }
    /// <summary>The guard's weight and velocity at the last parry's contact, whether it was intercepting, and how long the signal said was left (tests, debug).</summary>
    public (float Weight, float Velocity, bool Intercepting, float SignalLeft) LastParryTiming { get; private set; }
    /// <summary>Wear the clashes worked out for the weapons' zones, by weapon id. Items are indestructible for now, so
    /// nothing is applied: this is what would be.</summary>
    public readonly Dictionary<string, float> WearTally = new(StringComparer.Ordinal);
    /// <summary>Last blow's speed into a guard and the speed left of it (tests, debug).</summary>
    public (float In, float Out) LastBlockSpeeds { get; private set; }

    /// <summary>Raised for every parry between networked fighters: the digest a client sends the server to check
    /// (<see cref="ParryContactMessage"/>).</summary>
    public event Action<ParryContactMessage>? ParryReported;
    private uint _parrySequence;
    private bool _sendingParryEvent;
    private readonly List<int> _recoveryPool = new();

    /// <summary>The blow being resolved met the defender's wielded blade (not just the body or arm).</summary>
    public bool BladeContact { get; set; }

    /// <summary>True while the parry's own <see cref="HitDefendedEvent"/> is being raised, so CombatReactionSystem skips it.</summary>
    public bool SuppressHitDefendedReaction => _sendingParryEvent;

    /// <summary>
    /// A blow met a guard: returns false when the guard does not cover it (the hit lands as usual), true when the parry (or the
    /// soft block) settled it.
    /// </summary>
    public bool TryParry(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, in CharacterRayHit hit,
        DamageInput input, Vector3D<double> tip)
    {
        if (w.Kind is WeaponKind.Firearm or WeaponKind.Bow) return false;
        Entity target = hit.Target;
        if (!target.Has<CombatActionComponent>() || !target.Has<TransformComponent>() || !ActRules.CanAct(target, ActKind.Guard)) return false;
        var cfg = Config(e);
        var defender = _damage.DefenderOf(target, out var guard, hit.Point);
        if (guard == null) return false;
        var outcome = DefenseRules.Resolve(defender, input, hit.Collider.Zone, out var detail);
        // Bare-handed, the arms are the guard: a blow that meets a guarding arm from the front is on the guard even when it
        // lands outside the guard zone's box (the fists cover the face, above the mid zone).
        bool onArm = CombatRules.IsArm(hit.Bone);
        bool frontal = Vector3.Dot(-input.Direction, defender.Facing) > MathF.Cos(guard.GuardArcDegrees * 0.5f * MathF.PI / 180f);
        // The raised forearms also cover what is right behind them (head, neck, upper chest).
        bool behindArms = cfg.BehindGuardBones.Contains(hit.Bone, StringComparer.Ordinal);
        if (outcome == DefenseOutcome.None && defender.Blocking && (onArm || behindArms) && frontal) outcome = DefenseOutcome.Blocked;
        ref readonly var ta = ref target.Get<CombatActionComponent>();
        // The procedural block meets the blow out in front, often before the limb has finished coming up: a forearm (or shin)
        // already on its way into the blow's line takes it once it is part way there. Mid-move only the free limb on its
        // own side.
        bool midMove = ta.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        bool limbOut = midMove && CombatRules.DefenseBlocks(ta) && ta.DefendWeight >= cfg.BlockMeetRaise && CombatRules.IsLeftBone(hit.Bone) == ta.DefendSide > 0f;
        bool meeting = (ta.Blocking && ta.GuardRaise >= cfg.BlockMeetRaise) || limbOut;
        bool armedBlade = _weaponry.DefenderGuard(target) is { } gw0 && gw0.Kind != WeaponKind.Unarmed;
        bool checkedLeg = ta.Defense == AutoDefense.Check && meeting && CombatRules.IsLeg(hit.Bone);
        bool intercepted = ta.Defense == AutoDefense.Intercept && meeting && onArm && frontal;
        if (outcome == DefenseOutcome.None && (checkedLeg || intercepted || (BladeContact && armedBlade))) outcome = DefenseOutcome.Blocked;
        if (a.WonAgainst(target)) return false;
        if (a.StrikeRolled && a.StrikeDefender == target && !a.StrikeLands &&
            outcome == DefenseOutcome.None && defender.Blocking) outcome = DefenseOutcome.Blocked;
        if (outcome is not (DefenseOutcome.Blocked or DefenseOutcome.Parried or DefenseOutcome.GuardBroken)) return false;

        Vector3 dir = input.Direction;
        var tt = target.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(tt), left = Vector3.Cross(up, CombatRules.Facing(tt));

        var bones = SkeletonHierarchy.BoneMap(target);
        // The guarding arm nearest the blow.
        string armName = string.Empty;
        double nearest = double.MaxValue;
        foreach (var name in cfg.GuardArmBones)
        {
            if (!bones.TryGetValue(name, out var b) || !SkeletonHierarchy.IsAlive(b)) continue;
            double d = (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - hit.Point).Length;
            if (d < nearest) { nearest = d; armName = name; }
        }

        // ---- who parries with what
        var guardW = _weaponry.DefenderGuard(target);
        bool armed = guardW != null && guardW.Kind != WeaponKind.Unarmed;
        // A weapon in the guarding hand is out in front of that arm: a blow that meets the arm there has met the weapon first.
        var guardNode = _blocks.BlockNodeOf(target, ta);
        bool weaponArmLeft = guardNode != null ? CombatRules.LeftLimb(CombatRules.PhysicalLimb(target, guardNode.Limb)) : CombatRules.IsLeftBone(hit.Bone);
        bool onWeaponArm = armed && onArm && !checkedLeg && CombatRules.IsLeftBone(hit.Bone) == weaponArmLeft && (ta.Defense == AutoDefense.Intercept || ta.Blocking || BladeContact);
        bool onWeapon = armed && (detail.Rail != null || onWeaponArm) && !checkedLeg;
        bool defenderFlesh = !onWeapon;
        ZoneKind aZone = WeaponZones.StrikeZone(w, atk);
        ZoneMaterial aMat = w.Kind == WeaponKind.Unarmed ? ZoneMaterial.Flesh : WeaponZones.MaterialOf(w, aZone);
        ZoneKind dZone = defenderFlesh ? ZoneKind.Bludgeon : WeaponZones.ParryZone(guardW);
        ZoneMaterial dMat = defenderFlesh ? ZoneMaterial.Flesh : WeaponZones.MaterialOf(guardW, dZone);
        string guardBone = checkedLeg ? hit.Bone
            : onWeapon ? (weaponArmLeft ? cfg.LeftHandBone : cfg.RightHandBone)
            : armName;

        // ---- quality: timing, placement, strength
        // A guarding limb on its way into the blow's line is an intercept; one that is just up (a guard held, a blow with no
        // windup to read) is only a block; one that is not in the way yet is too late, and the blow lands.
        bool intercepting = CombatRules.DefenseBlocks(ta) && ta.DefendWeight >= cfg.BlockMeetRaise;
        float weight = intercepting ? ta.DefendWeight : ta.GuardRaise;
        float velocity = intercepting ? ta.DefendVelocity : 0f;
        float timing = ParryMath.Timing(weight, velocity, cfg.BlockMeetRaise);
        LastParryTiming = (weight, velocity, intercepting, ta.SignalEta - ta.SignalAge);
        // Blades that cross are in contact whatever either was doing: the weapons meet, and who is the faster and stronger decides.
        if (BladeContact) timing = MathF.Max(timing, cfg.BladeCrossTiming);
        else if (timing <= 0f || (!intercepting && !(ta.Blocking && ta.GuardRaise >= cfg.BlockMeetRaise))) return false;
        float placement = detail.Rail != null || (onArm && frontal) || checkedLeg ? cfg.PlacementOnLimb : cfg.PlacementOff;
        float attack = AttributesComponent.StrengthOf(e) * atk.Power * LimbConditionComponent.StrengthOf(e, CombatRules.LimbOf(CombatRules.PhysicalLimb(e, atk.Limb))) * (a.HeavyAttack ? 1.4f : 1f);
        Limb holdLimb = checkedLeg ? (CombatRules.IsLeftBone(hit.Bone) ? Limb.LegL : Limb.LegR) : (guardBone.EndsWith(".L", StringComparison.Ordinal) ? Limb.ArmL : Limb.ArmR);
        float hold = AttributesComponent.StrengthOf(target) * MathF.Max(cfg.MinGuardPower, guard.GuardPower) * LimbConditionComponent.StrengthOf(target, holdLimb)
                     * (checkedLeg ? cfg.ShinHoldScale : 1f);
        float quality = timing * placement * ParryMath.StrengthFactor(attack, hold);
        if (target.Has<CombatStyleComponent>())
        {
            var blockCfg = BlockSystem.Config(target);
            float hitH = Vector3.Dot((hit.Point - tt.Position).ToFloat(), up);
            var incomingBand = BlockMath.BandOf(hitH, blockCfg.LegBlockHeight, blockCfg.HighBlockHeight);
            int lineMatch = CombatRules.GuardLineMatch(target.Get<CombatStyleComponent>().ActiveGuard, incomingBand);
            quality = Math.Clamp(quality + (lineMatch > 0 ? 0.16f : lineMatch < 0 ? -0.14f : 0f), 0.05f, 1.25f);
        }

        // ---- the exchange
        float closing = MathF.Max(cfg.MinClosingSpeed, input.VelocityMps);
        float defenderMass = onWeapon ? guardW!.MassKg + cfg.WeaponGuardExtraMass : MathF.Max(cfg.MinFleshMass, CombatRules.MassOf(target) * cfg.FleshMassShare);
        float across = Vector3.Dot((hit.Point - tt.Position).ToFloat(), left);
        float sideSign = MathF.Abs(across) > cfg.SideDeadzone ? MathF.Sign(across) : ta.DefendSide != 0f ? MathF.Sign(ta.DefendSide) : 1f;
        var node = _blocks.BlockNodeOf(target, ta);
        float height = Vector3.Dot((hit.Point - tt.Position).ToFloat(), up);
        var hint = node?.Deflect ?? BlockMath.BandOf(height, BlockSystem.Config(target).LegBlockHeight, BlockSystem.Config(target).HighBlockHeight) switch
        {
            AttackHeight.High => ParryDeflect.Up,
            AttackHeight.Low => ParryDeflect.Down,
            _ => ParryDeflect.Aside,
        };
        Vector3 kickDir = ParryMath.KickDirection(hint, dir, left * sideSign, up);
        // Use the same contact frame for both springs, material damage and the report.
        // A rail can be a proxy hit on the arm, so only use its actual blade geometry.
        Vector3 normal = onWeapon ? Vector3.Zero : hit.Normal;
        if (onWeapon && _blades.TryBladeSegment(target, out var bladeA, out var bladeB, out _, out _))
            normal = BladeGeometrySystem.BladeNormal((bladeB - bladeA).ToFloat(), dir);
        if (ParryMath.TryContact(dir, normal, out var recoil, out float incidence))
        {
            kickDir = recoil;
            closing *= incidence;
        }
        bool atkLeft = CombatRules.LeftLimb(CombatRules.PhysicalLimb(e, atk.Limb));
        var atkSpring = _contact.SpringOf(e, w, CombatRules.PhysicalLimb(e, atk.Limb));
        bool defLeft = guardBone.EndsWith(".L", StringComparison.Ordinal);
        var defSpring = guardW != null
            ? WeaponSpringProfile.Of(guardW, LimbConditionComponent.StrengthOf(target, holdLimb))
            : new WeaponSpringProfile(cfg.FallbackSpringF, cfg.FallbackSpringZeta, cfg.FallbackSpringResponse);
        var ex = ParryMath.Exchange(input.MassKg, defenderMass, closing, quality, kickDir, atkSpring, defSpring, cfg.ParryRestitution,
            cfg.ParryKickScale, cfg.ParryMaxPeak, cfg.ParryDefenderShare);

        // Too slow to bounce apart, the two may bind and stay in contact. Otherwise the masses and closing speed decide the kicks.
        var met = new SurfacesMetEvent(target, atkLeft, w.Kind != WeaponKind.Unarmed, defLeft, onWeapon, cfg.ParryRestitution * closing * quality);
        if (!checkedLeg && CombatRules.PhysicalLimb(e, atk.Limb) is AttackLimb.HandL or AttackLimb.HandR) EventBus.Raise(e, ref met);
        // Blocked (on a weapon or an arm): the blow is cut short at once and the attacker goes to recovery (until its blade is back).
        if (a.State == CombatActionState.Active)
        {
            float activeT = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
            a.ChainQueued = a.QueuedStart = false;
            // To any recovery pose of the weapon's combat graph (drawn from the shared random), else the move's own recovery.
            w.ResolveGraph();
            _recoveryPool.Clear();
            for (int i = 0; i < w.PoseGraph.Count; i++) if (w.PoseGraph[i].Stage == PoseStage.Recovery) _recoveryPool.Add(i);
            float recoverFor = MathF.Max(AttackChain.Timing(atk).Recovery, cfg.MinBlockedRecovery);
            if (_recoveryPool.Count > 0 && a.PoseTo >= 0)
            {
                CombatRules.EnsureSeed(e, ref a);
                int pick = _recoveryPool[a.Random.Range(_recoveryPool.Count)];
                var from = CombatRules.Node(w, a.PoseTo);
                if (from != null) recoverFor = MathF.Max(cfg.MinRecoveredEdgeTime, CombatWeaponPrototype.EdgeTime(from, w.PoseGraph[pick], _weaponry.ModifiersOf(e).Speed));
                // Only advance PoseFrom to PoseTo if the swing actually got most of the way there; otherwise keep
                // PoseFrom so recovery doesn't snap forward to an unreached end-of-strike pose.
                if (activeT >= 0.65f) a.PoseFrom = a.PoseTo;
                a.PoseTo = pick;
            }
            else if (activeT < 0.75f)
            {
                a.Feinting = true;
                a.FeintReach = Math.Clamp(activeT / 0.75f, 0.2f, 1f);
            }
            CombatRules.Enter(ref a, CombatActionState.Recovery, recoverFor);
        }
        // Simultaneous mid-swing clash: interrupt defender's active swing too so two crossing blades clash symmetrically.
        if (ta.State == CombatActionState.Active)
        {
            ref var taMut = ref target.Get<CombatActionComponent>();
            taMut.ChainQueued = taMut.QueuedStart = false;
            CombatRules.Enter(ref taMut, CombatActionState.Recovery, cfg.MinBlockedRecovery);
        }
        // Guard break: an overwhelming blow against a non-parried guard breaks posture and staggers the defender.
        float guardThreshold = MathF.Max(1f, guard.GuardStrength) * (ta.Intent.Block ? 1.15f : 0.95f)
            * LimbConditionComponent.StrengthOf(target, holdLimb);
        bool guardBroken = !met.Bound && !ex.Parried && (outcome == DefenseOutcome.GuardBroken || input.Momentum > guardThreshold);
        if (guardBroken)
        {
            ref var taMut = ref target.Get<CombatActionComponent>();
            taMut.Blocking = false;
            taMut.GuardRaise = 0f;
            taMut.Defense = AutoDefense.None;
            taMut.DefendWeight = taMut.DefendVelocity = 0f;
        }
        // Blocking/parrying an impact draws oxygen proportional to absorbed impulse.
        LimbConditionSystem.Spend(target, Math.Clamp(ex.Impulse * 0.010f, 0.015f, 0.14f));
        if (!met.Bound)
        {
            _dynamics.Kick(e, atkLeft, atkSpring, ex.AttackerKick);
            _dynamics.Kick(target, defLeft, defSpring, ex.DefenderKick);
        }
        float recovery = _dynamics.TimeToLine(e, atkLeft);

        // ---- the clash: what each zone does to the other
        var clash = ClashMath.Resolve(aZone, aMat, WeaponZones.SharpnessOf(w, aZone), dZone, dMat, WeaponZones.SharpnessOf(guardW, dZone), ex.Impulse);
        if (clash.AttackerWear > 0f) AddWear(w.ID, clash.AttackerWear);
        if (clash.DefenderWear > 0f && guardW != null) AddWear(guardW.ID, clash.DefenderWear);
        float fleshOnDefender = (clash.DefenderCut + clash.DefenderBlunt) * cfg.ClashDamageScale;
        if (clash.DefenderFlesh && fleshOnDefender > cfg.MinFleshDamage && !string.IsNullOrEmpty(guardBone))
        {
            var onForearm = input;
            onForearm.BaseDamage = fleshOnDefender;
            onForearm.IgnoreGuard = true;
            onForearm.Contact = true;
            _damage.Strike(target, guardBone, onForearm, dir, out _, e);
        }
        float fleshOnAttacker = (clash.AttackerCut + clash.AttackerBlunt) * cfg.ClashDamageScale;
        if (clash.AttackerFlesh && fleshOnAttacker > cfg.MinFleshDamage)
        {
            bool cuts = ClashMath.Cuts(dZone);
            var back = cuts
                ? DamageInput.Melee(guardW?.DamageType ?? DamageType.Blade, guardW?.MassKg ?? 1f, closing, fleshOnAttacker, WeaponZones.SharpnessOf(guardW, dZone))
                : DamageInput.Melee(DamageType.Blunt, defenderMass, closing, fleshOnAttacker);
            back.IgnoreGuard = true;
            back.Contact = true;
            back = back.WithDirection(-dir);
            _damage.Strike(e, CombatRules.EffectorBone(CombatRules.PhysicalLimb(e, atk.Limb)), back, -dir, out _, target);
        }
        // A soft block lets some of the blow through to where it was going.
        if (ex.Through > 0.01f && !met.Bound)
        {
            var through = input;
            through.BaseDamage *= ex.Through;
            through.IgnoreGuard = true;
            through.Contact = CombatRules.IsArm(hit.Bone);
            _damage.ApplyHit(hit, through, e);
        }

        // The parry turns the blow, it doesn't throw anyone: the guard's balance feels a little of it.
        _balance.Push(target, dir * (input.Momentum * cfg.BalancePushShare * ex.Quality / MathF.Max(cfg.MinBalanceMass, CombatRules.MassOf(target))));

        // The riposte, and AI and the rest of the game hearing about it.
        if (!met.Bound && !guardBroken) _riposte.BlockedBy(e, target, guardBone, recovery);
        var resolvedOutcome = guardBroken ? DefenseOutcome.GuardBroken : (ex.Parried ? DefenseOutcome.Parried : DefenseOutcome.Blocked);
        _sendingParryEvent = !guardBroken;
        var ev = new HitDefendedEvent(target, e, hit.Bone, resolvedOutcome, input.Type, ex.Impulse,
            ex.DefenderKick.Length() * defSpring.PeakPerSpeed, met.Bound);
        EventBus.Send(ref ev);
        _sendingParryEvent = false;

        if (ParryReported != null && e.Has<NetworkIdComponent>() && target.Has<NetworkIdComponent>())
        {
            ParryReported(new ParryContactMessage
            {
                Sequence = ++_parrySequence,
                AttackerNetId = e.Get<NetworkIdComponent>().NetId.Id,
                DefenderNetId = target.Get<NetworkIdComponent>().NetId.Id,
                AttackerWeapon = w.ID,
                DefenderWeapon = guardW?.ID ?? string.Empty,
                AttackerZone = (byte)aZone,
                DefenderZone = (byte)dZone,
                Parried = ex.Parried,
                Quality = ex.Quality,
                Impulse = ex.Impulse,
                ClosingSpeed = closing,
                AttackerMass = input.MassKg,
                DefenderMass = defenderMass,
                Peak = ex.Peak,
            });
        }
        LastParry = new ParryReport(e, target, ex.Parried, ex.Quality, ex.Impulse, ex.Peak, ex.AttackerKick, recovery, aZone, dZone, clash);
        ParryCount++;
        LastBlockSpeeds = (closing, 0f);
        return true;
    }

    private void AddWear(string weapon, float wear)
    {
        WearTally.TryGetValue(weapon, out float w);
        WearTally[weapon] = w + wear;
    }
}

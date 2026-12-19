using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Automatic defence and strike contact.
///
/// <para><b>Procedural block</b> (<see cref="CombatActionComponent.AutoDefend"/>, and always while block is held). A character
/// that is not attacking and sees a blow coming (an opponent in front, within that move's reach, winding up or striking at
/// it) reacts after <see cref="CombatActionComponent.DefendReaction"/> (at its agility): it works out where the blow will
/// land and sticks the limb on that side out into its line, the forearm against a high blow
/// (<see cref="AutoDefense.Intercept"/>) and the shin against a low one (<see cref="AutoDefense.Check"/>). The guard comes
/// up with it and counts once it is up; the limbs meet forearm on forearm, shin on shin, shin on forearm. There is no
/// dodging: what happens next is strength against strength (see TryClash). A press of attack cancels it into a counter.</para>
///
/// <para><b>Contact.</b> When a fist or foot lands, where it met the target is kept (in the target's frame, so it moves with
/// it) until the move ends. AttackAnimationSystem stops the limb there plus <see cref="FollowThroughDepth"/>, so at close
/// range the strike lands on the body and drives a little into it instead of reaching through it.</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>How far past the point of contact a strike drives (m).</summary>
    public float FollowThroughDepth = 0.07f;
    /// <summary>Auto-defence spring (Hz at agility 1001) and damping.</summary>
    public float DefendFrequency = 7f;
    public float DefendDamping = 0.9f;

    private readonly Dictionary<Entity, Vector3> _defendPrev = new();

    private readonly record struct Contact(Entity Target, Vector3 Local, Vector3 Direction);
    private readonly Dictionary<Entity, Contact> _contacts = new();

    /// <summary>Last auto-defence picked (tests, debug): what, and against whom.</summary>
    public (AutoDefense Defense, Entity From) LastDefense { get; private set; }

    /// <summary>Where the current strike met its target (world), and the strike's direction; false when it has not landed.</summary>
    public bool TryContact(Entity attacker, out Vector3D<double> point, out Vector3 direction)
    {
        point = default; direction = default;
        if (!_contacts.TryGetValue(attacker, out var c) || !SkeletonHierarchy.IsAlive(c.Target) || !c.Target.Has<TransformComponent>()) return false;
        if (!attacker.Has<CombatActionComponent>() || attacker.Get<CombatActionComponent>().State is not (CombatActionState.Active or CombatActionState.Recovery))
            return false;
        var t = c.Target.Get<TransformComponent>();
        point = t.Position + Vector3.Transform(c.Local, t.Rotation).ToDouble();
        direction = c.Direction;
        return true;
    }

    private static bool Guarding(Entity target) =>
        target.Has<CombatActionComponent>() && target.Get<CombatActionComponent>().Blocking;

    /// <summary>
    /// Keeps where a strike met its target: the front of what it hit on the line the fist (or foot) travels, found by a
    /// thin cast along the strike from behind the tip (the sweep's own hit point can be anywhere along the forearm).
    /// </summary>
    private void RecordContact(Entity attacker, in CharacterRayHit hit, Vector3D<double> tip, Vector3 direction)
    {
        Entity target = hit.Target;
        Vector3D<double> point = hit.Point;
        var origin = tip - (direction * 0.5f).ToDouble();
        if (_damage.Raycast(origin, direction, 1.0f, out var surface, attacker, 0.04f, Guarding(target) ? null : IsBody) && surface.Target == target)
            point = surface.Point;
        RecordContact(attacker, target, point, direction);
    }

    private void RecordContact(Entity attacker, Entity target, Vector3D<double> point, Vector3 direction)
    {
        if (!target.Has<TransformComponent>()) return;
        var t = target.Get<TransformComponent>();
        Vector3 local = Vector3.Transform((point - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        _contacts[attacker] = new Contact(target, local, direction);
        if (_contacts.Count > 256) _contacts.Clear();
    }

    private void ClearContact(Entity e) => _contacts.Remove(e);

    // =========================================================================================================
    // Auto-defence
    // =========================================================================================================

    /// <summary>The blow coming at <paramref name="e"/> soonest: the attacker, its move and where the limb comes from.</summary>
    private bool IncomingBlow(Entity e, out Entity attacker, out AttackDefinition? move, out CombatWeaponPrototype? weapon)
        => IncomingBlow(e, out attacker, out move, out weapon, out _);

    private bool IncomingBlow(Entity e, out Entity attacker, out AttackDefinition? move, out CombatWeaponPrototype? weapon, out float timeLeft)
    {
        attacker = Entity.Null; move = null; weapon = null; timeLeft = 0f;
        var me = e.Get<TransformComponent>();
        Vector3 up = Up(me);
        float bestTime = float.MaxValue;
        foreach (var o in _entities)
        {
            if (o == e || !SkeletonHierarchy.IsAlive(o) || !o.Has<CombatActionComponent>() || !o.Has<TransformComponent>()) continue;
            ref readonly var oa = ref o.Get<CombatActionComponent>();
            if (oa.State is not (CombatActionState.Windup or CombatActionState.Active)) continue;
            if (Disabled(o)) continue;
            var w = CurrentWeapon(o);
            var atk = CurrentAttack(w, oa);
            if (w == null || atk == null || w.IsRanged) continue;
            var ot = o.Get<TransformComponent>();
            Vector3 to = (me.Position - ot.Position).ToFloat();
            to -= up * Vector3.Dot(to, up);
            float d = to.Length();
            float reach = MathF.Max(atk.HasRange ? atk.MaxRange : 0f, CombatReach(o, w) + 0.25f) + 0.3f;
            if (d < 1e-3f || d > reach) continue;
            // It must be coming at us: we are in front of the attacker.
            if (Vector3.Dot(to / d, Facing(ot)) < MathF.Cos(70f * MathF.PI / 180f)) continue;
            // Seconds until the blow is out (the windup left, at the attacker's speed).
            float left = oa.State == CombatActionState.Windup ? (oa.StateLength - oa.StateTime) / MathF.Max(0.1f, oa.Speed) : 0f;
            if (left < bestTime) { bestTime = left; attacker = o; move = atk; weapon = w; }
        }
        timeLeft = bestTime;
        return attacker != Entity.Null;
    }

    private static bool IsKick(AttackDefinition atk) => atk.Limb is AttackLimb.FootL or AttackLimb.FootR or AttackLimb.KneeL or AttackLimb.KneeR;

    /// <summary>How much longer a shin takes to come up than a forearm.</summary>
    public float CheckRaiseScale = 1.3f;
    /// <summary>Last block decision (tests, debug): could it block, (unused: no evasions), seconds left, seconds the block needs.</summary>
    public (bool CanBlock, bool CanEvade, float Remaining, float BlockTime) LastBlockDecision { get; private set; }

    /// <summary>
    /// Height (m, above the feet) under which a blow is met with the leg (the shin out across it) rather than the forearm.
    /// </summary>
    public float LegBlockHeight = 0.9f;
    /// <summary>How far (m) in front of the body the blocking forearm or shin meets the blow.</summary>
    public float BlockReach = 0.36f;
    /// <summary>Reaction time share when the block button is held: the guard is already up, so it answers quicker.</summary>
    public float ManualBlockReaction = 0.5f;

    /// <summary>
    /// The procedural block. A fighter that sees a blow coming (or that holds the block button) asks where it will land: a
    /// blow above <see cref="LegBlockHeight"/> is met with the forearm on that side (<see cref="AutoDefense.Intercept"/>),
    /// a lower one with the shin (<see cref="AutoDefense.Check"/>). The limb goes forward into the blow's line, about
    /// <see cref="BlockReach"/> in front, so the two limbs meet forearm on forearm (or shin on shin, shin on forearm). It
    /// only counts if the limb can get there before the blow lands. No evasions: the body stays where it is.
    /// </summary>
    // ---------------------------------------------------------------------------------------------------------
    // Busy limbs
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Limbs as bits: the left and right arm, the left and right leg.</summary>
    public const int BusyArmL = 1, BusyArmR = 2, BusyLegL = 4, BusyLegR = 8;

    /// <summary>
    /// The limbs a fighter can't block with right now: the arm throwing a punch (or holding a weapon through its swing, both
    /// for a two-handed one), both legs through a kick or knee (one kicks, the other is stood on), a hand holding a grip,
    /// and the arm held in a bind on its guard. The rest are free: a free foot still checks a low blow while the hands are
    /// busy, a free hand still takes a high one while a leg is.
    /// </summary>
    public int BusyLimbs(in CombatActionComponent a, CombatWeaponPrototype? w)
    {
        int busy = 0;
        if ((a.GripHands & 1) != 0) busy |= BusyArmL;
        if ((a.GripHands & 2) != 0) busy |= BusyArmR;
        bool moving = a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        if (moving && CurrentAttack(w, a) is { } atk)
        {
            busy |= atk.Limb switch
            {
                AttackLimb.HandL or AttackLimb.ElbowL => BusyArmL,
                AttackLimb.HandR or AttackLimb.ElbowR => BusyArmR,
                _ => BusyLegL | BusyLegR,
            };
            if (w != null && w.Kind != WeaponKind.Unarmed && w.Kind != WeaponKind.Shield)
                busy |= w.TwoHanded ? BusyArmL | BusyArmR : BusyArmR; // the weapon goes with its hand through the swing
        }
        return busy;
    }

    /// <summary>The limb that blocks a blow (<paramref name="low"/>: a leg, else an arm), on the side it comes in on
    /// (+1 left) or else the other side; false when both are busy.</summary>
    public static bool PickBlockLimb(bool low, float side, int busy, out float limbSide)
    {
        int left = low ? BusyLegL : BusyArmL, right = low ? BusyLegR : BusyArmR;
        bool leftFree = (busy & left) == 0, rightFree = (busy & right) == 0;
        limbSide = side;
        if (side >= 0f ? leftFree : rightFree) return true;
        if (side >= 0f ? rightFree : leftFree) { limbSide = -side; return true; }
        return false;
    }

    /// <summary>Last blocking limb picked (tests, debug): low (a leg) or high (an arm), its side (+1 left), and the busy limbs then.</summary>
    public (bool Low, float Side, int Busy) LastBlockLimb { get; private set; }

    private void StepDefense(Entity e, ref CombatActionComponent a, float dt, float speed, bool free, bool manualBlock, int busy = 0)
    {
        // Locked in a bind: the guard holds, coming up to full over a moment (not snapping to it), its point following the bind.
        a.SignalAge += dt;
        if (a.SignalFrom != Entity.Null && a.SignalAge > a.SignalEta + 0.6f) a.SignalFrom = Entity.Null;
        Entity attacker = Entity.Null;
        AttackDefinition? atk = null;
        float timeLeft = 0f;
        bool threat = (a.AutoDefend || manualBlock) && IncomingBlow(e, out attacker, out atk, out _, out timeLeft);
        if (!threat || !free)
        {
            a.DefendTimer = -1f;
            if (!free || (a.Defense != AutoDefense.None && !threat)) ReleaseDefense(ref a, dt, speed);
            return;
        }

        // Where the blow will land: the striking limb at full strike, aimed at the vital spot it is after.
        var me = e.Get<TransformComponent>();
        var at = attacker.Get<TransformComponent>();
        Vector3 up = Up(me);
        Vector3 from = (at.Position - me.Position).ToFloat();
        Vector3 flat = from - up * Vector3.Dot(from, up);
        Vector3 toward = flat.LengthSquared() > 1e-6f ? -Vector3.Normalize(flat) : -Facing(me);
        Vector3 ahead = Vector3.Normalize(flat.LengthSquared() > 1e-6f ? flat : Facing(me));
        Vector3 myLeft = Vector3.Cross(up, Facing(me));
        bool havePath = PredictStrike(attacker, atk!, out var root, out var tip);
        Vector3 travelDir = default; // which way the attacker's blade is travelling (unit), zero when unknown
        // The blow's path is the whole blade, not just the hand: the guard goes to where the attacker's weapon will be.
        if (havePath)
        {
            var finalHand = tip;
            var attackerWeapon = CurrentWeapon(attacker);
            if (attackerWeapon != null && attackerWeapon.Kind != WeaponKind.Unarmed)
            {
                Vector3 limbDir = (tip - root).ToFloat();
                if (limbDir.LengthSquared() > 1e-6f)
                {
                    limbDir = Vector3.Normalize(limbDir);
                    Vector3 bladeDir = limbDir;
                    // The blade sits at an angle to the forearm in the hand: take that from how the sword is drawn now and carry it
                    // to the limb's direction at the end of the swing.
                    if (TryBladeSegment(attacker, out var drawnGrip, out var drawnTip, out _, out _)
                        && TryLiveLimb(attacker, Asswipe.Client.Systems.Animation.AttackAnimationSystem.RootBone(atk!.Limb),
                            Asswipe.Client.Systems.Animation.AttackAnimationSystem.EffectorBone(atk.Limb), out var liveRoot, out var liveHandAt))
                    {
                        Vector3 liveLimb = (liveHandAt - liveRoot).ToFloat();
                        Vector3 drawn = drawnTip - drawnGrip;
                        if (liveLimb.LengthSquared() > 1e-6f && drawn.LengthSquared() > 1e-6f)
                        {
                            Vector3 from0 = Vector3.Normalize(liveLimb), to0 = Vector3.Normalize(drawn);
                            Vector3 axis = Vector3.Cross(from0, to0);
                            float sin = axis.Length(), cos = Math.Clamp(Vector3.Dot(from0, to0), -1f, 1f);
                            if (sin > 1e-4f) bladeDir = Vector3.Transform(limbDir, Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos)));
                        }
                    }
                    tip += (bladeDir * WeaponLength(attackerWeapon, atk!.Limb)).ToDouble();
                }
            }
            // Meet it on an intercept course, not at the end of the swing: the blow sweeps from where the weapon is now to where
            // it ends, and the guard goes to a point along the way (part way between the two, InterceptMid), so the blade is
            // there when the guard arrives instead of the guard waiting where the swing finishes.
            if (TryBladeSegment(attacker, out var liveGrip, out var liveTip, out _, out _))
            {
                float k = Math.Clamp(InterceptMid, 0f, 1f);
                Vector3 travel0 = (finalHand - liveGrip.ToDouble()).ToFloat();
                if (travel0.LengthSquared() > 1e-4f) travelDir = Vector3.Normalize(travel0);
                root = Vector3D.Lerp(liveGrip.ToDouble(), finalHand, k);
                tip = Vector3D.Lerp(liveTip.ToDouble(), tip, k);
                // Once the blade is moving (the sweep has its speed), the drawn blade itself is the best guide: carry it a short way
                // along its own motion instead of rebuilding it from the pose, which does not know how the sword sits in the hand.
                if (CurrentAttackerActive(attacker) && _tipVelocity.TryGetValue(attacker, out var bladeVel) && bladeVel.LengthSquared() > 1f)
                {
                    float ahead0 = Math.Clamp(BladeLookAhead, 0f, 0.3f);
                    travelDir = Vector3.Normalize(bladeVel);
                    root = liveGrip.ToDouble() + (bladeVel * (ahead0 * 0.6f)).ToDouble();
                    tip = liveTip.ToDouble() + (bladeVel * ahead0).ToDouble();
                }
            }
            else if (SkeletonHierarchy.BoneMap(attacker).TryGetValue(Asswipe.Client.Systems.Animation.AttackAnimationSystem.EffectorBone(atk!.Limb), out var liveBone) && SkeletonHierarchy.IsAlive(liveBone))
            {
                var liveHand = SkeletonHierarchy.ComputeWorldMatrix(liveBone).GetTranslation();
                tip = Vector3D.Lerp(liveHand, tip, Math.Clamp(InterceptMid, 0f, 1f));
            }
        }
        float tipHeight = havePath ? Vector3.Dot((tip - me.Position).ToFloat(), up) : (IsKick(atk!) ? 0.6f : HeightOf(atk!.Height));
        bool low = tipHeight < LegBlockHeight;

        if (a.Defense == AutoDefense.None || a.DefendFrom != attacker)
        {
            if (a.DefendTimer < 0f) a.DefendTimer = a.DefendReaction * (manualBlock ? ManualBlockReaction : 1f) / MathF.Max(0.1f, speed);
            a.DefendTimer -= dt;
            if (a.DefendTimer > 0f) { ReleaseDefense(ref a, dt, speed); return; }
            a.DefendTimer = -1f;
            a.DefendFrom = attacker;
            // Can the limb get there in time? The attack signal says how long until the blow lands; raising the forearm (or
            // the shin) into its path takes the guard's raise time at this fighter's agility, slower for a hurt limb.
            float remaining = a.SignalFrom == attacker ? a.SignalEta - a.SignalAge : timeLeft + 0.05f / MathF.Max(0.1f, speed);
            var guardWeapon = DefenderGuard(e);
            float raise = (guardWeapon?.GuardRaiseTime ?? 0.16f) / MathF.Max(0.1f, speed);
            float sideNow = BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip);
            // The block for where it lands: the weapon's block pose for that height (its limb and side), else a hand for a
            // high blow and a foot for a low one, whichever on that side is free, else the other side's.
            bool limbFree = ChooseBlock(e, ref a, tipHeight, sideNow, busy, out low, out sideNow);
            LastBlockLimb = (low, sideNow, busy);
            Limb blockLimb = low ? (sideNow >= 0f ? Limb.LegL : Limb.LegR) : (sideNow >= 0f ? Limb.ArmL : Limb.ArmR);
            float limb = MathF.Max(0.25f, LimbConditionComponent.StrengthOf(e, blockLimb));
            float blockTime = raise * (low ? CheckRaiseScale : 1f) / limb * (manualBlock ? 0.6f : 1f);
            bool canBlock = limbFree && remaining >= blockTime;
            a.Defense = !canBlock ? AutoDefense.None : low ? AutoDefense.Check : AutoDefense.Intercept;
            LastBlockDecision = (canBlock, false, remaining, blockTime);
            LastDefense = (a.Defense, attacker);
            if (a.Defense == AutoDefense.None)
            {
                // Too late: it stands and takes it (the timer keeps it from trying again for this blow).
                a.DefendFrom = attacker;
                a.DefendTimer = 10f;
                return;
            }
        }
        // The height can change as the blow comes (a kick that rises): pick again while it is still early, if a limb is free.
        else if (a.DefendWeight < 0.5f && BlockNeedsRepick(e, a, tipHeight, low))
        {
            if (!ChooseBlock(e, ref a, tipHeight, BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip), busy, out bool leg, out _))
            { ReleaseDefense(ref a, dt, speed); return; }
            a.Defense = leg ? AutoDefense.Check : AutoDefense.Intercept;
        }

        float side = BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip);
        // The limb that blocks may be the other side's when this side's is busy; and one that has become busy lets go. A
        // block pose keeps its own limb.
        if (BlockNodeOf(e, a) is { } blockNode)
        {
            if (!BlockLimbFree(e, a, busy)) { ReleaseDefense(ref a, dt, speed); return; }
            side = LeftLimb(blockNode.Limb) ? 1f : -1f;
        }
        else if (!PickBlockLimb(a.Defense == AutoDefense.Check, side, busy, out side)) { ReleaseDefense(ref a, dt, speed); return; }
        low = a.Defense == AutoDefense.Check;
        // The meeting point: on the blow's line where it passes BlockReach in front of us (its limb from the shoulder or hip
        // out to the aimed fist or foot); without the line, in front of us at the blow's height on its side.
        float height = havePath ? tipHeight : (low ? 0.6f : HeightOf(atk!.Height) + 0.2f);
        a.DefendPoint = me.Position.ToFloat() + up * height + ahead * BlockReach + myLeft * (side * 0.12f);
        if (havePath)
        {
            Vector3 r0 = root.ToFloat(), r1 = tip.ToFloat();
            Vector3 seg = r1 - r0;
            Vector3 guardSpot = me.Position.ToFloat() + up * height + ahead * BlockReach;
            float len2 = seg.LengthSquared();
            // The blade meets it on the attacker's blade's outer part (the extreme end of the weapon), not near the hand.
            float u = len2 > 1e-6f ? Math.Clamp(Vector3.Dot(guardSpot - r0, seg) / len2, MeetOnBladeMin, 1f) : 1f;
            a.DefendPoint = r0 + seg * u;
            // Never past our own body or further out than a limb reaches.
            Vector3 rel = a.DefendPoint - me.Position.ToFloat();
            float fwd = Vector3.Dot(rel, ahead);
            // A weapon crosses the blow out in front with the arm extended (the middle of the blade is the meeting point); bare
            // hands meet it close, forearm on forearm.
            float bladeReachLength = low ? 0f : GuardBladeLength(e);
            bool crossing = bladeReachLength > 0.05f;
            float clamped = crossing ? Math.Clamp(fwd, BladeCrossNear, BladeCrossFar) : Math.Clamp(fwd, 0.22f, 0.6f);
            a.DefendPoint += ahead * (clamped - fwd);
            Vector3 prevBlade = a.DefendBlade;
            a.DefendBlade = default;
            if (crossing)
            {
                // The blade lies across the attacker's: the guard's own forward-and-up line, made perpendicular to the incoming
                // blade (a crossing at the middle, point toward the opponent, as the fencing plates show).
                Vector3 incoming = seg.LengthSquared() > 1e-6f ? Vector3.Normalize(seg) : ahead;
                // The blade stands up and out toward the opponent (tip toward them, never the other way), leaned sideways to the
                // side the blow comes from by the normal of the plane the attacker's blade sweeps through, so the two cross as an X
                // and the attacker's blade cannot slide past. The side comes from the blow (stable), not from the geometry, so the
                // blade never flips between frames.
                Vector3 crossDir = ahead * 0.7f + up * 0.55f;
                Vector3 lean = myLeft * side;
                if (travelDir.LengthSquared() > 0.5f)
                {
                    Vector3 planeNormal = Vector3.Cross(travelDir, incoming);
                    if (planeNormal.LengthSquared() > 1e-4f)
                    {
                        planeNormal = Vector3.Normalize(planeNormal);
                        lean = planeNormal * (Vector3.Dot(planeNormal, myLeft * side) >= 0f ? 1f : -1f);
                    }
                }
                crossDir += lean * 0.6f;
                if (crossDir.LengthSquared() > 1e-6f)
                {
                    crossDir = Vector3.Normalize(crossDir);
                    // Smoothed, so a wobble in the prediction does not whip the blade about.
                    if (prevBlade.LengthSquared() > 0.5f && Vector3.Dot(prevBlade, crossDir) > 0f)
                        crossDir = Vector3.Normalize(Vector3.Lerp(prevBlade, crossDir, 1f - MathF.Exp(-12f * dt)));
                    a.DefendBlade = crossDir;
                }
            }
            float h = Vector3.Dot(rel, up);
            if (low && h < 0.35f) a.DefendPoint += up * (0.35f - h);
        }
        // The meeting point is a smoothed target, not read fresh each frame: the attacker's aim and the pose it is predicted from
        // wobble as it winds up, and a limb chasing that wobble jumps. (No spring on it: the guard goes where the solver says.)
        if (_defendPrev.TryGetValue(e, out var smoothFrom) && a.DefendWeight > 0.02f && Vector3.DistanceSquared(smoothFrom, a.DefendPoint) < 1f)
            a.DefendPoint = Vector3.Lerp(smoothFrom, a.DefendPoint, 1f - MathF.Exp(-DefendPointFollow * dt));
        _defendPrev[e] = a.DefendPoint;
        a.DefendDirection = toward;
        a.DefendSide = side;
        // A parry is an intercept: the guarding limb or weapon goes in so it meets the blow on its way, not before. It holds
        // back (the stance's guard, weight 0) until the blow is InterceptLead from landing, then rises into its line, still
        // moving when they meet. One that was up and still when the blow came (a feint, a late swing) is only an early block.
        float untilLanding = a.SignalFrom == attacker ? a.SignalEta - a.SignalAge : timeLeft + 0.05f / MathF.Max(0.1f, speed);
        // The signal's time is the move's planned timing, sent before the graph sets its real (slower or faster) windup and
        // strike: read what is left from the attacker's own state instead.
        var attackerState = attacker.Get<CombatActionComponent>();
        // A sword's blade is out past the hand: it meets the guard early in the strike, a fist later.
        float contactShare = CurrentWeapon(attacker) is { Kind: not WeaponKind.Unarmed } ? ActiveBladeContactShare : ActiveContactShare;
        if (attackerState.State == CombatActionState.Windup)
        {
            float activeLength = 0.2f;
            if (CurrentWeapon(attacker) is { } aw && Node(aw, attackerState.PoseTo) is { } fromNode && Node(aw, attackerState.ComboIndex) is { } strikeNode)
                activeLength = CombatWeaponPrototype.EdgeTime(fromNode, strikeNode);
            float rate = MathF.Max(0.1f, attackerState.Speed);
            untilLanding = (attackerState.StateLength - attackerState.StateTime) / rate + contactShare * activeLength / rate;
        }
        // Once the blow is out: the blade reaches the meeting point about ActiveContactShare of the way through the strike (the
        // guard goes to a point along the swing, not its end), whatever the signal's planned timing said.
        if (attackerState.State == CombatActionState.Active)
            untilLanding = MathF.Max(0f, attackerState.StateLength * contactShare - attackerState.StateTime) / MathF.Max(0.1f, attackerState.Speed);
        float goIn = InterceptLead / MathF.Max(0.1f, speed);
        float want = untilLanding <= goIn || a.DefendWeight > 0.2f ? 1f : 0f;
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, want, DefendFrequency * speed, DefendDamping, dt);
        a.DefendWeight = Math.Clamp(a.DefendWeight, 0f, 1.1f);
    }

    /// <summary>Seconds before a blow lands at which the guarding limb starts to go in (at agility 1001): it is part way in
    /// and still rising when they meet.</summary>
    public float InterceptLead = 0.09f;
    /// <summary>How fast (1/s) the guard's meeting point follows the blow's predicted line once the guard is coming up.</summary>
    public float DefendPointFollow = 18f;
    /// <summary>How fast a guard comes up to full when a bind takes hold (per second).</summary>
    /// <summary>How far in front of the body (m) a weapon crosses the blow: the middle of the blade, so the arm is out and the hand nearer.</summary>
    public float BladeCrossNear = 0.7f, BladeCrossFar = 1.0f;
    /// <summary>How far along the swing (0 where the weapon is now, 1 where it ends) the guard goes to meet it.</summary>
    public float InterceptMid = 0.25f;
    /// <summary>The guard meets the attacker's blade no nearer its hand than this share of the blade (0 = hand, 1 = tip).</summary>
    public float MeetOnBladeMin = 0.6f;
    /// <summary>How far through the strike's active window the blade reaches the guard's meeting point (it is on the way, not at the end).</summary>
    public float ActiveContactShare = 0.4f;
    /// <summary>The same for a blade: it reaches the guard early in the strike, as the sweep now follows the sword itself.</summary>
    public float ActiveBladeContactShare = 0.1f;
    /// <summary>How far ahead (s) the guard carries the attacker's drawn blade along its own motion to find where to meet it.</summary>
    public float BladeLookAhead = 0.08f;

    private static bool CurrentAttackerActive(Entity attacker) =>
        attacker.Has<CombatActionComponent>() && attacker.Get<CombatActionComponent>().State == CombatActionState.Active;

    /// <summary>Which side of the defender (+1 its left, -1 its right) a blow comes in on: the side the striking limb swings
    /// from, seen from the defender, or where its aimed tip is when the path is known and clearly off centre.</summary>
    private static float BlowSide(Entity attacker, AttackDefinition atk, in TransformComponent me, in TransformComponent at, Vector3 up, Vector3 myLeft,
        bool havePath, Vector3D<double> tip)
    {
        Vector3 attackerLeft = Vector3.Cross(up, Facing(at));
        float limbSide = LeftLimb(atk.Limb) ? 1f : -1f;
        Vector3 limbRoot = (at.Position - me.Position).ToFloat() + attackerLeft * (0.18f * limbSide);
        float side = Vector3.Dot(limbRoot, myLeft);
        // A hook or a round kick comes round from its own side; a straight blow at an off-centre spot comes in on that side.
        if (havePath && atk.Direction != MoveDirection.Side)
        {
            float tipSide = Vector3.Dot((tip - me.Position).ToFloat(), myLeft);
            if (MathF.Abs(tipSide) > 0.08f) side = tipSide;
        }
        return side >= 0f ? 1f : -1f;
    }

    private void ReleaseDefense(ref CombatActionComponent a, float dt, float speed)
    {
        if (a.Defense == AutoDefense.None) { a.DefendWeight = 0f; a.DefendVelocity = 0f; a.BlockPose = -1; a.BlockPoseId = null; return; }
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, 0f, DefendFrequency * 0.7f * speed, 1f, dt);
        if (a.DefendWeight <= 0.01f && MathF.Abs(a.DefendVelocity) < 0.05f)
        {
            a.Defense = AutoDefense.None;
            a.DefendFrom = Entity.Null;
            a.DefendWeight = a.DefendVelocity = 0f;
            a.BlockPose = -1; a.BlockPoseId = null;
        }
    }

    /// <summary>The auto-defence is a block (intercept or check) and is going in, not out.</summary>
    private static bool DefenseBlocks(in CombatActionComponent a) =>
        a.Defense is AutoDefense.Intercept or AutoDefense.Check && a.DefendFrom != Entity.Null && a.DefendTimer < 0f && a.DefendVelocity >= -0.05f;
}

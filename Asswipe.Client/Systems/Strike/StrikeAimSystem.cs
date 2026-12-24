using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Strike targeting. Every strike solves toward a vital spot on the opponent instead of wherever its pose happens to put
/// the fist or foot: the move names the spot (<see cref="AttackDefinition.Aim"/>: the jaw, the solar plexus, the liver, a
/// thigh...) or takes one by its height. Through the windup the spot is tracked on the opponent's moving body, and the gap
/// between it and where the strike pose puts the limb at full extension becomes an IK offset
/// (<see cref="CombatActionComponent.AimOffset"/>, in the attacker's own frame). AttackAnimationSystem adds it to the
/// striking limb's IK target in step with the strike, so the windup looks as authored and the blow bends onto the spot as
/// it goes out; the hit sweep follows the same shifted limb. Once the blow is out the aim is committed (the offset stops
/// tracking), so a defender who moves still makes it miss. With <see cref="StrikeAimConfigComponent.StrikeLock"/> (the
/// default) the spot itself is fixed in the world when the move starts: the windup bends the limb onto that point, not
/// onto the opponent's body as it moves, so a strike never tracks its target. The offset is kept within
/// <see cref="StrikeAimConfigComponent.MaxAimShift"/> and the limb's reach.
/// </summary>
public sealed class StrikeAimSystem : EntitySystem
{
    [Dependency] private VitalPointSystem _vitals = default!;
    [Dependency] private AttackAnimationSystem _attackAnim = default!;
    [Dependency] private StrikePoseSystem _poses = default!;

    public static StrikeAimConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StrikeAimConfigComponent>() ? e.Get<StrikeAimConfigComponent>() : new StrikeAimConfigComponent();

    /// <summary>Last strike lock (tests, debug): attacker, the spot's name and the world point it was locked at.</summary>
    public (Entity Attacker, string Spot, Vector3D<double> Point) LastLock { get; private set; }

    /// <summary>Last aim (tests, debug): attacker, the spot's name, its world point and the posed tip it bent from.</summary>
    public (Entity Attacker, string Spot, Vector3D<double> Point, Vector3D<double> PosedTip) LastAim { get; private set; }

    /// <summary>
    /// Tracks the aim for a character's current move: through the windup the limb is bent onto the vital spot (locked where
    /// it was when the move started, see <see cref="StrikeAimConfigComponent.StrikeLock"/>) and the offset eased
    /// in; once the blow is out it is held; between moves it lets go.
    /// </summary>
    public void StepAim(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, float dt)
    {
        var cfg = Config(e);
        var atk = w != null && w.HasMoves ? CombatRules.CurrentAttack(w, a) : null;
        bool striking = a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        Entity target = a.StrikeTarget;
        if (!cfg.StrikeTargeting || atk == null || !striking || atk.HasChain || atk.Kind != MoveKind.Strike || string.Equals(atk.Aim, "None", StringComparison.OrdinalIgnoreCase)
            || target == Entity.Null || !SkeletonHierarchy.IsAlive(target) || CombatRules.IsDown(target))
        {
            a.AimWeight = MathF.Max(0f, a.AimWeight - dt * cfg.AimReleaseRate);
            if (a.AimWeight <= 0f) { a.AimOffset = Vector3.Zero; a.AimBone = null; a.PoseAim = false; }
            return;
        }
        // The line follows the target through the windup. A strike thrown straight from a pose (no windup in the pose
        // graph) aims over the first part of its own travel instead.
        bool direct = a.State == CombatActionState.Active && w!.IsPoseGraph && CombatRules.Node(w, a.PoseFrom) is not { Stage: PoseStage.Windup }
            && a.StateTime < a.StateLength * cfg.DirectAimShare;
        // A strike pose (captured in the Animation Editor) aims every limb it stores at the spot plus its offset.
        if (StepPoseAim(e, ref a, cfg, atk, target, direct, dt)) return;
        if (a.State != CombatActionState.Windup && !direct) return; // committed: the line no longer follows the target

        string spot = a.AimOverride ?? StrikePoseSystem.MatchedSpot(a, _poses.StrikeBand(atk)) ?? _vitals.AimSpot(atk);
        // Strike lock: the spot is taken once, where it is when the move starts, and held there in the world. The limb
        // still bends onto it as the attacker's own body moves, but it no longer follows the opponent.
        Vector3D<double> vital = a.AimLockPoint;
        bool haveVital = a.AimLocked && cfg.StrikeLock;
        if (!haveVital)
        {
            haveVital = _vitals.TryVitalPoint(target, spot, atk, out vital);
            if (haveVital && cfg.StrikeLock) { a.AimLocked = true; a.AimLockPoint = vital; LastLock = (e, spot, vital); }
        }
        if (!haveVital || !_attackAnim.TryStrikeLimb(e, atk, 1f, out var root, out var tip))
        {
            a.AimWeight = MathF.Max(0f, a.AimWeight - dt * cfg.AimReleaseRate);
            return;
        }
        var t = e.Get<TransformComponent>();
        // The body does not step in during a blow (its feet step through combat movement), so aim from where it stands.
        Vector3 rootAt = (root - t.Position).ToFloat();
        Vector3 tipAt = (tip - t.Position).ToFloat();
        Vector3 want = (vital - t.Position).ToFloat();
        // Within the limb's reach from its shoulder or hip.
        float length = (tipAt - rootAt).Length() * cfg.AimReachSlack;
        Vector3 fromRoot = want - rootAt;
        if (fromRoot.Length() > length && fromRoot.LengthSquared() > 1e-8f) want = rootAt + Vector3.Normalize(fromRoot) * length;
        Vector3 shift = want - tipAt;
        if (shift.Length() > cfg.MaxAimShift) shift *= cfg.MaxAimShift / shift.Length();
        if (!float.IsFinite(shift.X + shift.Y + shift.Z)) return;
        // Kept in the attacker's own frame, so it travels with the body.
        a.AimOffset = Vector3.Transform(shift, Quaternion.Inverse(t.Rotation));
        a.AimBone = spot;
        a.AimVital = vital;
        float progress = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / (a.StateLength * (direct ? cfg.DirectAimShare : 1f)), 0f, 1f) : 1f;
        // A counter already knows where it is going (the opening is right there): fully aimed from the start.
        if (a.Countering) progress = 1f;
        a.AimWeight = MathF.Max(a.AimWeight, progress * progress * (3f - 2f * progress));
        LastAim = (e, spot, vital, tip);
    }

    /// <summary>
    /// The aim of a strike pose (true: handled): the vital spot followed through the windup (or the first part of a strike
    /// thrown straight from a pose), held once the blow is out; the weight eases in the same way as the single-limb aim.
    /// </summary>
    private bool StepPoseAim(Entity e, ref CombatActionComponent a, StrikeAimConfigComponent cfg, AttackDefinition atk, Entity target, bool direct, float dt)
    {
        var strike = _poses.PoseStrikeOf(atk, e);
        if (strike == null) { a.PoseAim = false; return false; }
        if (a.State != CombatActionState.Windup && !direct && a.PoseAim) return true; // committed
        a.AimOffset = Vector3.Zero;
        string spot = a.AimOverride ?? StrikePoseSystem.MatchedSpot(a, strike.Band) ?? _poses.PoseSpot(e, atk, strike);
        // Strike lock: the vital point is taken once, when the move starts, and held there in the world.
        Vector3D<double> vital = a.AimLockPoint;
        if (!(a.AimLocked && cfg.StrikeLock))
        {
            if (!_vitals.TryVitalPoint(target, spot, atk, out vital))
            {
                a.AimWeight = MathF.Max(0f, a.AimWeight - dt * cfg.AimReleaseRate);
                return true;
            }
            if (cfg.StrikeLock) { a.AimLocked = true; a.AimLockPoint = vital; LastLock = (e, spot, vital); }
        }
        a.AimPoint = vital;
        a.AimBone = spot;
        a.AimVital = vital;
        a.PoseAim = true;
        float progress = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / (a.StateLength * (direct ? cfg.DirectAimShare : 1f)), 0f, 1f) : 1f;
        if (a.Countering || (a.State != CombatActionState.Windup && !direct)) progress = 1f;
        a.AimWeight = MathF.Max(a.AimWeight, progress * progress * (3f - 2f * progress));
        var t = e.Get<TransformComponent>();
        var end = t.Position;
        string hand = AttackAnimationSystem.EffectorBone(AttackAnimationSystem.LimbOf(e, atk));
        var weapon = strike.Effectors.FirstOrDefault(x => x.Bone == hand && strike.Aims(hand) && x.Tip.LengthSquared() > 1e-6f);
        if (weapon != null && _attackAnim.TryStrikeLimb(e, atk, 1f, out _, out var wrist))
        {
            // Correct the authored endpoint once. At close range let the edge meet the target
            // along its length instead of retracting the wrist to put the point on it.
            end = wrist + Vector3.Transform(weapon.Tip, t.Rotation).ToDouble();
            var shift = Vector3.Transform((StrikePoseSystem.PoseAimTarget(e, a, weapon) - end).ToFloat(), Quaternion.Inverse(t.Rotation));
            shift.Z = MathF.Max(0f, shift.Z);
            float limit = MathF.Max(0f, cfg.MaxAimShift);
            if (shift.LengthSquared() > limit * limit) shift = Vector3.Normalize(shift) * limit;
            if (float.IsFinite(shift.LengthSquared())) a.AimOffset = shift;
        }
        LastAim = (e, spot, vital, end);
        return true;
    }

    /// <summary>
    /// Where a blow will go at full strike (world): the striking limb's shoulder or hip and its fist or foot, with the aim it
    /// is solving toward. Used by the defender to read the blow.
    /// </summary>
    public bool PredictStrike(Entity attacker, AttackDefinition atk, out Vector3D<double> root, out Vector3D<double> tip)
    {
        if (!_attackAnim.TryStrikeLimb(attacker, atk, 1f, out root, out tip)) return false;
        if (attacker.Has<CombatActionComponent>() && attacker.Has<TransformComponent>())
        {
            ref readonly var a = ref attacker.Get<CombatActionComponent>();
            var rot = attacker.Get<TransformComponent>().Rotation;
            // Use the full aim: the defender reads where the blow is going, not how far the attacker has bent it yet.
            if (a.AimBone != null && a.PoseAim && _poses.PoseStrikeOf(atk, attacker) is { } ps && ps.Effectors.FirstOrDefault(x => ps.Aims(x.Bone) && x.Bone == AttackAnimationSystem.EffectorBone(CombatRules.PhysicalLimb(attacker, atk.Limb))) is { } fx)
                // DefensePointSystem adds weapon reach to this wrist position.
                tip = fx.Tip.LengthSquared() > 1e-6f
                    ? tip + Vector3.Transform(a.AimOffset, rot).ToDouble()
                    : StrikePoseSystem.PoseAimTarget(attacker, a, fx);
            else if (a.AimBone != null) tip += Vector3.Transform(a.AimOffset, rot).ToDouble();
        }
        return true;
    }

    /// <summary>The aim offset (world) to add to a striking limb at strike weight <paramref name="strike"/>.</summary>
    public static Vector3 AimShift(Entity rig, in CombatActionComponent a, float strike)
    {
        if (a.AimWeight <= 0f || !rig.Has<TransformComponent>()) return Vector3.Zero;
        return Vector3.Transform(a.AimOffset, rig.Get<TransformComponent>().Rotation) * (a.AimWeight * Math.Clamp(strike, 0f, 1.2f));
    }
}

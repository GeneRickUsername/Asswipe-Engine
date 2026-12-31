using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Track the selected vital point through windup and active travel. An evade commits this blow to the last
/// tracked world point. Recovery keeps the final aim while the animation blends back to guard.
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
    /// Update both authored strike contacts and single-limb strikes from the same target tracking rules.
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
        if (a.State == CombatActionState.Recovery) return;
        // DirectAimShare controls blend-in only. Tracking continues for the entire active phase.
        bool direct = a.State == CombatActionState.Active && w!.IsPoseGraph && CombatRules.Node(w, a.PoseFrom) is not { Stage: PoseStage.Windup }
            && a.StateTime < a.StateLength * cfg.DirectAimShare;
        // A strike pose (captured in the Animation Editor) aims every limb it stores at the spot plus its offset.
        if (StepPoseAim(e, ref a, cfg, atk, target, direct, dt)) return;

        string spot = a.AimOverride ?? StrikePoseSystem.MatchedSpot(a, _poses.StrikeBand(atk)) ?? _vitals.AimSpot(atk);
        bool haveVital = TrackVital(e, ref a, cfg, target, spot, atk, out var vital);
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
        if (a.Countering || (a.State == CombatActionState.Active && !direct)) progress = 1f;
        a.AimWeight = MathF.Max(a.AimWeight, progress * progress * (3f - 2f * progress));
        LastAim = (e, spot, vital, tip);
    }

    /// <summary>
    /// A dodge freezes the previous sample, before the defender moved. Only a new move resets the lock.
    /// </summary>
    private bool TrackVital(Entity attacker, ref CombatActionComponent action, in StrikeAimConfigComponent cfg,
        Entity target, string spot, AttackDefinition attack, out Vector3D<double> point)
    {
        if (action.AimLocked)
        {
            point = action.AimLockPoint;
            return true;
        }

        bool evading = target.Has<CombatMovementComponent>() && target.Get<CombatMovementComponent>().Evading;
        if (evading && action.AimBone == spot)
            point = action.AimVital;
        else if (!_vitals.TryVitalPoint(target, spot, attack, out point))
            return false;

        if (cfg.StrikeLock || evading)
        {
            action.AimLocked = true;
            action.AimLockPoint = point;
            LastLock = (attacker, spot, point);
        }
        return true;
    }

    private bool StepPoseAim(Entity e, ref CombatActionComponent a, StrikeAimConfigComponent cfg, AttackDefinition atk, Entity target, bool direct, float dt)
    {
        var strike = _poses.PoseStrikeOf(atk, e);
        if (strike == null) { a.PoseAim = false; return false; }
        a.AimOffset = Vector3.Zero;
        string spot = a.AimOverride ?? StrikePoseSystem.MatchedSpot(a, strike.Band) ?? _poses.PoseSpot(e, atk, strike);
        if (!TrackVital(e, ref a, cfg, target, spot, atk, out var vital))
        {
            a.AimWeight = MathF.Max(0f, a.AimWeight - dt * cfg.AimReleaseRate);
            return true;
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
        PoseStrikeEffector? weapon = null;
        for (int ei = 0; ei < strike.Effectors.Count; ei++)
        {
            var x = strike.Effectors[ei];
            if (x.Bone == hand && strike.Aims(hand) && x.Tip.LengthSquared() > 1e-6f) { weapon = x; break; }
        }
        if (weapon != null && _attackAnim.TryStrikeLimb(e, atk, 1f, out _, out var wrist))
        {
            // Correct from the authored endpoint each frame. At close range let the edge meet the target
            // along its length instead of retracting the wrist to put the point on it.
            var extension = weapon.Extension(_poses.HeldBlade(e)?.MeleeLength() ?? 0f);
            end = wrist + Vector3.Transform(weapon.Tip + extension, t.Rotation).ToDouble();
            var shift = Vector3.Transform((StrikePoseSystem.PoseAimTarget(e, a, weapon) - end).ToFloat(), Quaternion.Inverse(t.Rotation));
            shift.Z = MathF.Max(-MathF.Max(0f, extension.Z), shift.Z);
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
            if (a.AimBone != null && a.PoseAim && _poses.PoseStrikeOf(atk, attacker) is { } ps)
            {
                string effBone = AttackAnimationSystem.EffectorBone(CombatRules.PhysicalLimb(attacker, atk.Limb));
                PoseStrikeEffector? fx = null;
                for (int ei = 0; ei < ps.Effectors.Count; ei++)
                {
                    var x = ps.Effectors[ei];
                    if (x.Bone == effBone && ps.Aims(x.Bone)) { fx = x; break; }
                }
                if (fx != null)
                {
                    // DefensePointSystem adds weapon reach to this wrist position.
                    tip = fx.Tip.LengthSquared() > 1e-6f
                        ? tip + Vector3.Transform(a.AimOffset, rot).ToDouble()
                        : StrikePoseSystem.PoseAimTarget(attacker, a, fx);
                }
            }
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

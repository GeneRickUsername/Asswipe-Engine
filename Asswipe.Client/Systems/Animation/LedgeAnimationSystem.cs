using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Hanging from a ledge and pulling up onto it: the hang key (arms up, body against the wall) on a spring, handing over to
/// the crouch key as the body comes over the top, with the hands put on the edge by IK and stepping along it as it shimmies
/// (a surveyor wheel for the hands).
///
/// <para>Split out of ManeuverAnimationSystem, which still calls <see cref="PoseLedge"/> and <see cref="ClaimLimbs"/> at the same
/// points of its overlay and IK-overrides stages. The tuning is the rig's <see cref="LedgePoseConfigComponent"/>; the spring is
/// its <see cref="LedgePoseStateComponent"/>.</para>
/// </summary>
public sealed class LedgeAnimationSystem : EntitySystem
{
    /// <summary>Last frame's ledge weights: the hang key and the climb's crouch (tests, debug).</summary>
    public (float Hang, float Crouch) LastLedge { get; private set; }
    /// <summary>Last frame's hand targets on the edge, in character space (tests, debug).</summary>
    public (Vector3 Left, Vector3 Right) LastGrips { get; private set; }

    private static bool Has(Entity rig) => rig.Has<LedgePoseConfigComponent>() && rig.Has<LedgePoseStateComponent>();

    /// <summary>True while the rig owes a ledge pose (hanging, pulling up, or the key letting go).</summary>
    public bool IsActive(Entity rig) => Has(rig) && rig.Get<LedgePoseStateComponent>().Active;

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    /// <summary>
    /// Poses a hang or a pull-up. The hang key comes in on a spring when the edge is caught; pulling up, it hands over to
    /// the crouch key as the body comes over the top (and the crouch spring stands it up after). Returns true while the
    /// ledge owns the pose; false once its spring has let go (the normal layers take over).
    /// </summary>
    public bool PoseLedge(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, float air, bool record)
    {
        if (!Has(rig)) return false;
        ref readonly var cfg = ref rig.Get<LedgePoseConfigComponent>();
        ref var st = ref rig.Get<LedgePoseStateComponent>();

        bool hanging = move.Mode == MovementMode.LedgeHang;
        bool climbing = move.Mode == MovementMode.LedgeClimb;
        float t = move.ClimbProgress;
        float over = climbing ? Smooth(Math.Clamp((t - cfg.CrouchStart) / cfg.CrouchSpan, 0f, 1f)) : 0f;
        float target = hanging ? 1f : climbing ? 1f - over : 0f;
        float w = st.Active ? st.Weight : 0f, v = st.Active ? st.Velocity : 0f;
        if (climbing) { w = target; v = 0f; } // the climb's own curve
        else SpringDamper.Step(ref w, ref v, target, cfg.HangFrequency, cfg.HangDamping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, cfg.MaxWeight);
        bool ledge = hanging || climbing;
        if (!ledge && w <= cfg.SettleWeight) { st = new LedgePoseStateComponent(); return false; }
        st.Active = true; st.Weight = w; st.Velocity = v;

        if (!ledge) { ev.Blend(cfg.HangPose, Math.Clamp(w, 0f, 1f)); return false; } // let go: fading out under the jump pose
        // What was there before (the jump pose) under the catch.
        if (air > cfg.MinBlend) ev.Blend(cfg.JumpPose, air * (1f - Math.Clamp(w, 0f, 1f)));
        ev.Blend(cfg.HangPose, Math.Clamp(w, 0f, 1f));
        if (over > cfg.MinBlend) ev.Blend(cfg.CrouchPose, over);
        if (record) LastLedge = (Math.Clamp(w, 0f, 1f), over);
        return true;
    }

    /// <summary>
    /// The hands on the edge (claimed IK chains) and, hanging, the feet against the wall. Shimmying, each hand is a surveyor
    /// wheel along the edge: planted while the body slides past it, then reaching ahead over the other, half a cycle apart,
    /// so a short shimmy is a small step and a long one a sequence of big ones. Pulling up, the hands hold the edge while
    /// the body rises past them, then let go to the pose as it comes over the top.
    /// </summary>
    public void ClaimLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        if (!Has(rig)) return;
        ref readonly var cfg = ref rig.Get<LedgePoseConfigComponent>();
        bool climbing = move.Mode == MovementMode.LedgeClimb;
        float t = move.ClimbProgress;
        // Character space (+X left, +Y up, +Z forward = into the wall). The edge relative to the body:
        float edgeY = move.LedgeHeight - move.ClimbRise;
        float edgeZ = move.LedgeDistance - move.ClimbForward;
        bool hands = !climbing || t < cfg.HandsUntil;
        bool feet = !climbing || t < cfg.FeetUntil;
        // Handing back to the pose: the targets slide onto where the keys put the limb before the claim ends, so the
        // release does not snap (the hands and feet are pose-locked, so their committed transforms are the pose).
        float handBack = climbing ? Smooth(Math.Clamp((t - cfg.HandBackStart) / cfg.HandBackSpan, 0f, 1f)) : 0f;
        float footBack = climbing ? Smooth(Math.Clamp((t - cfg.FootBackStart) / cfg.FootBackSpan, 0f, 1f)) : 0f;
        var bones = SkeletonHierarchy.BoneMap(rig);

        float step = cfg.ShimmyStep;
        float cycle = 2f * MathF.Max(0.05f, step);
        float speed = MathF.Abs(move.ShimmyVelocity);
        float liftScale = Math.Clamp(speed / MathF.Max(1e-3f, cfg.FullLiftSpeed), 0f, 1f);
        float travel = move.LedgeTravel;
        float halfWidth = cfg.GripHalfWidth, gripLift = cfg.GripLift, raise = cfg.GripRaise, forward = cfg.GripForward;
        Vector3 Hand(float side, float phaseOffset)
        {
            float phase = GaitSequenceSampler.Wrap01(travel / cycle + phaseOffset);
            float along, lift = 0f;
            if (phase < 0.5f) along = float.Lerp(step * 0.5f, -step * 0.5f, phase / 0.5f);
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-step * 0.5f, step * 0.5f, e);
                lift = MathF.Sin(u * MathF.PI) * gripLift * liftScale;
            }
            // Travel is + toward the body's left (+X): while planted (first half) a hand drifts from +step/2 to -step/2
            // relative to the body as the body slides past it, then reaches ahead again; backwards it all runs in reverse.
            return new Vector3(side * halfWidth + along, edgeY + raise + lift, edgeZ + forward);
        }

        Vector3 left = Hand(1f, 0f), right = Hand(-1f, cfg.RightHandPhase);
        if (move.PlayerControlled) LastGrips = (left, right);

        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            string bone = spec.EndEffectorBone;
            Vector3 local;
            float back;
            if (bone == cfg.HandLeftBone && hands) { local = left; back = handBack; }
            else if (bone == cfg.HandRightBone && hands) { local = right; back = handBack; }
            else if (bone == cfg.FootLeftBone && feet) { local = new Vector3(cfg.FootLeftOffset.X, edgeY + cfg.FootLeftOffset.Y, edgeZ + cfg.FootLeftOffset.Z); back = footBack; }
            else if (bone == cfg.FootRightBone && feet) { local = new Vector3(cfg.FootRightOffset.X, edgeY + cfg.FootRightOffset.Y, edgeZ + cfg.FootRightOffset.Z); back = footBack; }
            else continue;
            var target = RigPoseMath.ToWorld(rig, local);
            if (back > 0f && bones.TryGetValue(bone, out var effector) && SkeletonHierarchy.IsAlive(effector))
            {
                var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
                target += (posed - target) * back;
            }
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }
}

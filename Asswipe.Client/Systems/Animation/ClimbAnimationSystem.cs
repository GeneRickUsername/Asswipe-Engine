using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Climbing a wall (block / climb held at a wall): the hang key under it (arms up, body close in), and all four limbs on
/// the face by IK. They step in diagonal pairs (left hand with right foot, then right hand with left foot), each a
/// surveyor wheel along the way the body climbs: planted while the body moves past, then lifting off the face and reaching
/// ahead. Up, down, sideways or diagonally, the same wheel turns in that direction.
///
/// <para>Split out of ManeuverAnimationSystem, which still calls <see cref="PoseClimb"/> at its overlay stage (the climb
/// owns the pose, so the other layers stay off) and <see cref="ClaimLimbs"/> at the IK-overrides stage. The tuning is the rig's
/// <see cref="ClimbPoseConfigComponent"/>; the per-rig spring is its <see cref="ClimbPoseStateComponent"/>.</para>
/// </summary>
public sealed class ClimbAnimationSystem : EntitySystem
{
    /// <summary>Last frame's climb (the player): key weight, and the four limb targets in character space (tests, debug).</summary>
    public float LastClimbWeight { get; private set; }
    public (Vector3 HandL, Vector3 HandR, Vector3 FootL, Vector3 FootR) LastClimbLimbs { get; private set; }

    /// <summary>True while the rig owes a climb pose (the key is up or still easing out).</summary>
    public bool IsActive(Entity rig) => rig.Has<ClimbPoseStateComponent>() && rig.Get<ClimbPoseStateComponent>().Active;

    /// <summary>Blends the climbing key in or out. True while it owns the pose (the other layers stay off).</summary>
    public bool PoseClimb(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<ClimbPoseConfigComponent>() || !rig.Has<ClimbPoseStateComponent>()) return false;
        ref readonly var cfg = ref rig.Get<ClimbPoseConfigComponent>();
        ref var st = ref rig.Get<ClimbPoseStateComponent>();

        bool on = move.Mode == MovementMode.Climb;
        if (!on && !st.Active) { if (record) LastClimbWeight = 0f; return false; }
        if (!st.Active)
        {
            st = new ClimbPoseStateComponent { Active = true, Distance = move.ClimbDistance };
        }

        float w = st.Weight, v = st.Velocity;
        SpringDamper.Step(ref w, ref v, on ? 1f : 0f, cfg.Frequency, cfg.Damping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, cfg.MaxWeight);
        // Character-space direction of the climb (+X is the body's left: the velocity's "right" is -X).
        Vector2 vel = new(-move.ClimbVelocity.X, move.ClimbVelocity.Y);
        if (on && vel.LengthSquared() > cfg.DirectionDeadzoneSq) st.Direction = Vector2.Normalize(vel);
        if (on && rig.Has<TransformComponent>())
        {
            var t = rig.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var origin = t.Position + (up * cfg.FaceRayHeight).ToDouble();
            if (Core.WorldQuery.RaycastWorld(origin, -move.WallNormal, cfg.FaceRayLength, out var hit)) st.Distance = hit.Distance;
        }
        if (!on && w <= cfg.SettleWeight && MathF.Abs(v) < cfg.SettleVelocity)
        {
            st = new ClimbPoseStateComponent();
            if (record) LastClimbWeight = 0f;
            return false;
        }
        st.Weight = w;
        st.Velocity = v;
        float k = Math.Clamp(w, 0f, 1f);
        if (record) LastClimbWeight = k;
        if (k > 0.001f) ev.Blend(cfg.HangPose, k * cfg.HangWeight);
        return on;
    }

    /// <summary>Puts the hands and feet on the face (claimed chains), stepping in diagonal pairs as the body climbs.</summary>
    public void ClaimLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        if (!rig.Has<ClimbPoseConfigComponent>() || !rig.Has<ClimbPoseStateComponent>()) return;
        ref readonly var cfg = ref rig.Get<ClimbPoseConfigComponent>();
        var st = rig.Get<ClimbPoseStateComponent>();
        if (!st.Active || st.Weight <= 0.02f) return;

        float w = Math.Clamp(st.Weight, 0f, 1f);
        Vector2 dir = st.Direction;
        float face = st.Distance; // the face, character +Z from the body centre
        float step = cfg.Step, lift = cfg.Lift;
        float cycle = 2f * MathF.Max(0.05f, step);
        float travel = move.ClimbTravel.X + move.ClimbTravel.Y;
        float speed = move.ClimbVelocity.Length();
        float liftScale = Math.Clamp(speed / MathF.Max(1e-3f, cfg.FullLiftSpeed), 0f, 1f);

        Vector3 Limb(Vector2 rest, float offFace, float phaseOffset)
        {
            float phase = GaitSequenceSampler.Wrap01(travel / cycle + phaseOffset);
            float along, lifted = 0f;
            if (phase < 0.5f) along = float.Lerp(step * 0.5f, -step * 0.5f, phase / 0.5f);
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-step * 0.5f, step * 0.5f, e);
                lifted = MathF.Sin(u * MathF.PI) * lift * liftScale;
            }
            Vector2 p = rest + dir * along;
            return new Vector3(p.X, p.Y, face - offFace - lifted);
        }

        var handL = Limb(cfg.HandRest, cfg.HandOffFace, cfg.HandLeftPhase);
        var handR = Limb(cfg.HandRest with { X = -cfg.HandRest.X }, cfg.HandOffFace, cfg.HandRightPhase);
        var footL = Limb(cfg.FootRest, cfg.FootOffFace, cfg.FootLeftPhase);
        var footR = Limb(cfg.FootRest with { X = -cfg.FootRest.X }, cfg.FootOffFace, cfg.FootRightPhase);
        if (move.PlayerControlled) LastClimbLimbs = (handL, handR, footL, footR);

        var bones = SkeletonHierarchy.BoneMap(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            string bone = spec.EndEffectorBone;
            Vector3 local;
            if (bone == cfg.HandLeftBone) local = handL;
            else if (bone == cfg.HandRightBone) local = handR;
            else if (bone == cfg.FootLeftBone) local = footL;
            else if (bone == cfg.FootRightBone) local = footR;
            else continue;
            var target = RigPoseMath.ToWorld(rig, local);
            if (w < 0.999f && bones.TryGetValue(bone, out var effector) && SkeletonHierarchy.IsAlive(effector))
            {
                var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
                target = posed + (target - posed) * w;
            }
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }
}

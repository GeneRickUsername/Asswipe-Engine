using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Animation;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The arms and knees of a body that is stumbling or falling. <see cref="Step"/> works out each frame which way the body is
/// going over and how much the arms catch it (it also gives the catching arms muscle); <see cref="Pose"/> writes the stumble
/// pose (arms out wide, knees bent) and the catch pose (arms to the floor the way it falls) into the OverlayAdditive stage.
/// HitReactionSystem calls both from its own update and pose handler so the ordering with the knockdown and the self-righting
/// blend is unchanged. Tuning and bone names come from the rig's <see cref="FallPoseConfigComponent"/>.
/// </summary>
public sealed class FallPoseSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;

    public static FallPoseConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<FallPoseConfigComponent>() ? e.Get<FallPoseConfigComponent>() : new FallPoseConfigComponent();

    /// <summary>The falling direction and how much the arms catch (0..1), each frame of a stumble or the fall after it.</summary>
    public void Step(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        var cfg = Config(entity);
        float want = 0f;
        Vector3 dir = reaction.StumbleDirection;
        if (_ragdolls.TryGetDynamicBody(entity, cfg.HipsBody, out _, out var hips) && _ragdolls.TryGetDynamicBody(entity, cfg.ChestBody, out _, out var chest))
        {
            Vector3 lean = (chest - hips).ToFloat(); lean.Y = 0f;
            if (lean.LengthSquared() > 1e-4f) dir = Vector3.Normalize(lean);
            // while it balances the arms are ArmSelfPreservationSystem's (counter-balance, grab, brace): want stays 0
        }
        if (reaction.Falling || reaction.Tripped)
        {
            reaction.TripTime += dt;
            bool moving = _ragdolls.RootBodySpeed(entity) > cfg.CatchMovingSpeed;
            if (reaction.TripTime < cfg.CatchSeconds && (moving || reaction.TripTime < cfg.CatchMinSeconds)) want = 1f;
            else { reaction.Falling = false; reaction.Tripped = false; }
        }
        float awake = RagdollComponent.ConsciousFactor(ragdoll.Consciousness) * LimbConditionComponent.GainOf(entity);
        want *= Math.Clamp(awake * cfg.CatchAwakeGain, 0f, 1f);
        reaction.CatchDirection = dir;
        reaction.Catch += (want - reaction.Catch) * MathF.Min(1f, dt * (want > reaction.Catch ? cfg.CatchRise : cfg.CatchFall));
        if (reaction.Catch > 0.05f) ragdoll.Muscle = MathF.Max(ragdoll.Muscle, cfg.CatchMuscle * reaction.Catch * awake);
    }

    /// <summary>Writes the stumble and catch poses for a knocked-down rig into the evaluation.</summary>
    public void Pose(in PoseEvaluationEvent ev, in HitReactionComponent r)
    {
        if (r.Stumbling) PoseStumble(ev, r.StumbleTime);
        if (r.Catch > 0.01f) PoseCatch(ev, r);
    }

    /// <summary>Stumbling: the arms thrown out wide for balance (windmilling a little) and the knees bent to catch the weight.</summary>
    private static void PoseStumble(in PoseEvaluationEvent ev, float t)
    {
        Entity rig = ev.RootEntity;
        var cfg = Config(rig);
        var bones = SkeletonHierarchy.BoneMap(rig);
        float w = Math.Clamp(t / MathF.Max(1e-3f, cfg.StumbleBlendTime), 0f, 1f);
        const float deg = MathF.PI / 180f;
        float wave = MathF.Sin(t * cfg.StumbleWaveRate) * cfg.StumbleWaveDegrees;
        if (bones.TryGetValue(cfg.LeftArm, out var ul))
            RigPoseMath.RotateBoneInCharSpace(rig, ul, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -(cfg.StumbleArmDegrees + wave) * w * deg));
        if (bones.TryGetValue(cfg.RightArm, out var ur))
            RigPoseMath.RotateBoneInCharSpace(rig, ur, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (cfg.StumbleArmDegrees - wave) * w * deg));
        foreach (var (thigh, shin) in new[] { (cfg.LeftThigh, cfg.LeftShin), (cfg.RightThigh, cfg.RightShin) })
        {
            if (bones.TryGetValue(thigh, out var th))
                RigPoseMath.RotateBoneInCharSpace(rig, th, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, cfg.StumbleThighDegrees * w * deg));
            if (bones.TryGetValue(shin, out var sh))
                RigPoseMath.RotateBoneInCharSpace(rig, sh, ev.WorkingBones, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -cfg.StumbleShinDegrees * w * deg));
        }
    }

    /// <summary>
    /// Zero-keyframe directional Ukemi fall-catch: flexed shock-absorbing arms extend forward on a forward fall,
    /// slap out at 35-45 deg with chin tucked on a backward/sideways breakfall so the ragdoll's motors absorb impact safely.
    /// </summary>
    private static void PoseCatch(in PoseEvaluationEvent ev, in HitReactionComponent r)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<TransformComponent>()) return;
        Vector3 local = Vector3.Transform(r.CatchDirection, Quaternion.Inverse(rig.Get<TransformComponent>().Rotation)); // +Z forward, +X left
        float w = Math.Clamp(r.Catch, 0f, 1f);
        if (w <= 1e-3f) return;
        if (new Vector2(local.X, local.Z).LengthSquared() < 1e-4f) local = -Vector3.UnitZ;

        var bones = SkeletonHierarchy.BoneMap(rig);
        var sample = Asswipe.Shared.Animation.ParametricAirModel.EvaluateFallRecovery(new Asswipe.Shared.Animation.ParametricFallRecoveryInput
        {
            BraceWeight = w,
            ImpactDirChar = local,
        });
        if (sample.Active)
            ProceduralAnimationSystem.ApplyAirSample(rig, Entity.Null, bones, ev.WorkingBones, in sample, w, applyRootRotation: false);
    }
}

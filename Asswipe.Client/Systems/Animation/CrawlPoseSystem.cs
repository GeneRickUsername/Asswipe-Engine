using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The pose of a body without legs (<see cref="LostLegsComponent.Crawl"/>): on its belly with its head up, the arms pulling it
/// along in turn as far as it really moves. It goes over whatever else the body was doing. How it looks is in
/// <see cref="CrawlPoseConfigComponent"/>.
/// </summary>
public sealed class CrawlPoseSystem : EntitySystem
{
    [Dependency] private RigGroundingSystem _grounding = default!;

    private const float Radians = MathF.PI / 180f;

    /// <summary>Where in its stroke (0..1) the left arm is. The right one is half a stroke behind.</summary>
    private readonly RigMap<float> _stroke = new();

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        var rig = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.Priority) return;
        if (!rig.Has<LostLegsComponent>() || !rig.Has<SkeletonComponent>() || rig.Get<LostLegsComponent>().Crawl is not (> 0f and var crawl)) { _stroke.Remove(rig); return; }
        var cfg = rig.Has<CrawlPoseConfigComponent>() ? rig.Get<CrawlPoseConfigComponent>() : new CrawlPoseConfigComponent();
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(cfg.Hips, out var hips) || !bones.TryGetValue(cfg.Trunk, out var trunk)) return;
        float weight = crawl * crawl * (3f - 2f * crawl);
        var pose = ev.WorkingBones;

        // The whole body lies down about its hips, whatever bend the trunk had.
        Vector3 at = RigPoseMath.CharPosition(rig, hips, pose), along = RigPoseMath.CharPosition(rig, trunk, pose) - at;
        float turn = MathF.Atan2(along.Z, along.Y), lying = (90f - cfg.TrunkDegrees) * Radians;
        RigPoseMath.TransformRoot(rig, _grounding.RootBone(rig), pose, Quaternion.CreateFromAxisAngle(Vector3.UnitX, (lying - turn) * weight),
            at, Vector3.UnitY * ((cfg.HipHeight - at.Y) * weight));
        if (bones.TryGetValue(cfg.Neck, out var neck))
            RigPoseMath.RotateBoneInCharSpace(rig, neck, pose, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -cfg.NeckDegrees * Radians * weight));

        float speed = rig.Has<CombatMovementComponent>() ? rig.Get<CombatMovementComponent>().Velocity.Length() : 0f;
        float stroke = (_stroke.GetValueOrDefault(rig) + speed * ev.DeltaTime / MathF.Max(0.05f, 2f * cfg.StrokeLength)) % 1f;
        _stroke[rig] = stroke;
        Reach(cfg.ArmL, cfg.HandL, stroke, 1f);
        Reach(cfg.ArmR, cfg.HandR, stroke + 0.5f, -1f);

        void Reach(string shoulder, string wrist, float phase, float side)
        {
            if (!bones.TryGetValue(shoulder, out var arm) || !bones.TryGetValue(wrist, out var hand)) return;
            Vector3 points = RigPoseMath.CharPosition(rig, hand, pose) - RigPoseMath.CharPosition(rig, arm, pose);
            if (points.LengthSquared() < 1e-6f) return;
            float down = (cfg.ReachDegrees + (cfg.PullDegrees - cfg.ReachDegrees) * (0.5f - 0.5f * MathF.Cos(MathF.Tau * phase))) * Radians;
            var to = Vector3.Normalize(new Vector3(side * MathF.Tan(cfg.ArmsOutDegrees * Radians), -MathF.Sin(down), MathF.Cos(down)));
            var turned = QuaternionExtensions.CreateFromTwoVectors(Vector3.Normalize(points), to);
            RigPoseMath.RotateBoneInCharSpace(rig, arm, pose, Quaternion.Slerp(Quaternion.Identity, turned, weight));
        }
    }
}

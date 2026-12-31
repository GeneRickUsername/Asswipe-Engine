using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Physics;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Where the posed body stands relative to the floor: the root bone, the hip height, the height the posed legs stand at (for
/// foot planting and the guard's stance) and the lowest point of a rolling body. Split out of ManeuverAnimationSystem so
/// the layers that lower or turn the body (that one, the guard) share it. The tuning is the rig's
/// <see cref="RigGroundingConfigComponent"/>.
/// </summary>
public sealed class RigGroundingSystem : EntitySystem
{
    /// <summary>Per rig: the lower foot's height in the rest pose, in metres above the rig root (same for every rig of a shape).</summary>
    private readonly RigMap<float> _restFoot = new();
    private readonly Dictionary<string, BonePoseSample> _restWorking = new(StringComparer.Ordinal);

    private static readonly RigGroundingConfigComponent Fallback = new();

    private static RigGroundingConfigComponent Config(Entity rig) =>
        rig.Has<RigGroundingConfigComponent>() ? rig.Get<RigGroundingConfigComponent>() : Fallback;

    /// <summary>The rig's root bone (the hips' top-most bone parent under the rig).</summary>
    public Entity RootBone(Entity rig)
    {
        if (rig.Has<SkeletonComponent>())
        {
            Entity root = rig.Get<SkeletonComponent>().RootBone;
            if (SkeletonHierarchy.IsAlive(root) && root.Has<BoneComponent>()) return root;
        }
        return SkeletonHierarchy.BoneMap(rig).TryGetValue(Config(rig).HipsBone, out var hips) ? hips : Entity.Null;
    }

    public float HipHeight(Entity rig, Dictionary<string, BonePoseSample> working)
    {
        var cfg = Config(rig);
        return SkeletonHierarchy.BoneMap(rig).TryGetValue(cfg.HipsBone, out var hips)
            ? MathF.Max(cfg.HipFloor, RigPoseMath.CharPosition(rig, hips, working).Y)
            : cfg.HipFallback;
    }

    /// <summary>
    /// Character-space height the posed legs stand at, and the rig's rest-pose foot height (cached): the average of the two
    /// feet when they are close together in height (<see cref="RigGroundingConfigComponent.FootMergeTolerance"/>), else the
    /// lower foot. Lowering the root by (this - rest) puts the standing foot (or both) on the floor.
    /// </summary>
    public float GroundedFootHeight(Entity rig, in PoseEvaluationEvent ev, out float restHeight)
    {
        var cfg = Config(rig);
        var bones = SkeletonHierarchy.BoneMap(rig);
        float low = float.MaxValue, high = float.MinValue;
        foreach (string name in cfg.FootBones)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            float y = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones).Y;
            low = MathF.Min(low, y); high = MathF.Max(high, y);
        }
        restHeight = RestFootHeight(rig, in cfg, ev);
        if (low == float.MaxValue) return restHeight;
        return RigPoseMath.StandingFootHeight(low, high, cfg.FootMergeTolerance);
    }

    /// <summary>Unified mass-weighted Center of Mass of the posed body in character space (from the rig's RagdollProfilePrototype).</summary>
    public Vector3 CenterOfMass(Entity rig, Dictionary<string, BonePoseSample> working)
    {
        var profile = BodyCenterOfMass.ResolveProfile(rig, Proto);
        if (BodyCenterOfMass.TryComputeFromPose(rig, profile, b => RigPoseMath.CharMatrix(rig, b, working), out var com, out _))
            return com;
        return new Vector3(0f, HipHeight(rig, working), 0f);
    }

    /// <summary>Lowest point of the body surface in character space (0 = the floor under the root), including head crown &amp; back/knee thickness.</summary>
    public float LowestBodyPoint(Entity rig, Dictionary<string, BonePoseSample> working)
    {
        var bones = SkeletonHierarchy.BoneMap(rig);
        float lowest = float.PositiveInfinity;
        foreach (var contact in Config(rig).RollContacts)
        {
            if (!bones.TryGetValue(contact.Bone, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            Matrix4x4 m = RigPoseMath.CharMatrix(rig, bone, working);
            float radius = contact.Bone switch
            {
                "chest" => MathF.Max(contact.Radius, 0.16f),
                "spine" => MathF.Max(contact.Radius, 0.15f),
                "hips"  => MathF.Max(contact.Radius, 0.14f),
                "shin.L" or "shin.R" => MathF.Max(contact.Radius, 0.08f),
                "foot.L" or "foot.R" => MathF.Max(contact.Radius, 0.065f),
                _ => contact.Radius
            };
            lowest = MathF.Min(lowest, m.Translation.Y - radius);
            // The head bone's origin sits at the base of the skull; sample the crown too so upside-down rolls never clip the head!
            if (contact.Bone == "head")
            {
                Vector3 upAxis = new(m.M21, m.M22, m.M23);
                float upLen = upAxis.Length();
                if (upLen > 1e-4f)
                {
                    Vector3 crown = m.Translation + upAxis * (0.14f / upLen);
                    lowest = MathF.Min(lowest, crown.Y - 0.115f);
                }
            }
            // Sample upper back/shoulder-blade midpoint along chest +Y so rolling over the upper back clears the floor cleanly.
            else if (contact.Bone == "chest")
            {
                Vector3 upAxis = new(m.M21, m.M22, m.M23);
                float upLen = upAxis.Length();
                if (upLen > 1e-4f)
                {
                    Vector3 upperBack = m.Translation + upAxis * (0.18f / upLen);
                    lowest = MathF.Min(lowest, upperBack.Y - 0.15f);
                }
            }
        }
        return lowest;
    }

    private float RestFootHeight(Entity rig, in RigGroundingConfigComponent cfg, in PoseEvaluationEvent ev)
    {
        if (_restFoot.TryGetValue(rig, out float cached)) return cached;

        PoseMath.CopyInto(_restWorking, ev.RestPose);
        var bones = SkeletonHierarchy.BoneMap(rig);
        float height = float.MaxValue;
        foreach (string name in cfg.FootBones)
            if (bones.TryGetValue(name, out Entity bone) && SkeletonHierarchy.IsAlive(bone))
                height = MathF.Min(height, RigPoseMath.CharPosition(rig, bone, _restWorking).Y);

        if (height == float.MaxValue) height = 0f;
        _restFoot[rig] = height;
        return height;
    }
}

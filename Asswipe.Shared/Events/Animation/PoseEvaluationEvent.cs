using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Events.Animation;

/// <summary>
/// Sent by AnimationEvaluationSystem for each <see cref="PoseEvaluationStage"/>. <see cref="WorkingBones"/> holds the
/// rig's local bone transforms by bone name (seeded from the rest pose, then base pose); handlers blend into it.
/// <see cref="Poses"/> is the shared compiled-pose cache: fetch poses by <c>ProtoId&lt;PosePrototype&gt;</c> from it.
/// <see cref="Baked"/> holds the same poses baked for this rig (every bone, effectors already solved): layers that move
/// between whole poses lerp those with <see cref="PoseBaking.BlendBaked(Dictionary{string, BonePoseSample}, RigSkeleton, BakedPose?, BakedPose?, float, float)"/>.
/// </summary>
public record struct PoseEvaluationEvent(
    Entity RootEntity,
    float DeltaTime,
    PoseEvaluationStage Stage,
    PoseCache Poses,
    Dictionary<string, BonePoseSample> WorkingBones,
    IReadOnlyDictionary<string, BonePoseSample> RestPose,
    AnimationGraphPrototype? Graph,
    BakedPoseSet? Baked = null)
{
    /// <summary>
    /// The one call a layer uses to blend a pose in: lerps the working bones toward pose <paramref name="id"/> by
    /// <paramref name="weight"/> (times each bone's own weight), only the bones <paramref name="mask"/> accepts (null = every
    /// bone the pose owns). The pose is the rig's bake (authored effectors solved) when there is one, else the compiled pose.
    /// Returns false when the pose does not exist.
    /// </summary>
    public readonly bool Blend(ProtoId<PosePrototype> id, float weight, Func<string, bool>? mask = null)
    {
        if (!Lookup.TryGet(id, out var pose)) return false;
        Extensions.PoseMath.BlendPoseIntoWorking(WorkingBones, pose, weight, mask);
        return true;
    }

    /// <summary>As <see cref="Blend(ProtoId{PosePrototype}, float, Func{string, bool}?)"/> for a pose already in hand (a
    /// captured snapshot, a carry-over crossfade).</summary>
    public readonly void Blend(CompiledPose? pose, float weight, Func<string, bool>? mask = null)
        => Extensions.PoseMath.BlendPoseIntoWorking(WorkingBones, pose, weight, mask);

    /// <summary>Poses by id for masked / compiled-pose layers: baked for this rig (chains solved) when it can be, else compiled.</summary>
    /// <summary>Whether poses are fetched mirrored (a left-handed weapon plays its right-handed animations reflected).</summary>
    public bool MirrorPoses;

    public readonly PoseLookup Lookup => new(Poses, Baked, MirrorPoses);

    /// <summary>The rig's bones by name (the shared per-rig map, <see cref="SkeletonHierarchy.BoneMap"/>). Read only.</summary>
    public Dictionary<string, Entity>? RigBones { get; init; }
    public readonly Dictionary<string, Entity> Bones => RigBones ?? SkeletonHierarchy.BoneMap(RootEntity);

    /// <summary>The baked pose for this rig, when there is one.</summary>
    public readonly BakedPose? Bake(ProtoId<PosePrototype> id) => Baked != null && Baked.TryGet(id, out var b) ? b : null;
}


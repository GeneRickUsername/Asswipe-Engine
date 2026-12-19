using Asswipe.Shared.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Events.Animation;

/// <summary>
/// Layers AnimationEvaluationSystem asks for, in this order, once per rig per frame. Every subscriber filters on
/// <see cref="PoseEvaluationEvent.Stage"/>, so the layer order is fixed by the evaluator and not by subscription order.
/// </summary>
public enum PoseEvaluationStage : byte
{
    /// <summary>Movement layer on top of the base pose (ProceduralLocomotionSystem gait pose sequences).</summary>
    Locomotion,

    /// <summary>
    /// Absolute and masked pose layers on top of locomotion: they lerp the working bones toward authored poses (maneuvers,
    /// guard, attacks, pose chains, sneak crouch, fight strikes and recovery snapshots, clinch reach, falls, pain clutch).
    /// </summary>
    OverlayPose,

    /// <summary>
    /// After every OverlayPose handler: additive and reactive layers that rotate bones relative to the pose built so far
    /// (upper-body look, counter-balance, hit reactions, head loll), so no absolute lerp can erase them afterwards.
    /// </summary>
    OverlayAdditive,

    /// <summary>
    /// After every OverlayAdditive handler, before the pose is committed: layers that must win over all the others whatever order
    /// their handlers run in (a wound being pressed owns the arms over strikes, guards and clinches).
    /// </summary>
    Priority,

    /// <summary>
    /// The pose is final: place IK effector targets from it (ProceduralLocomotionSystem writes FabrikChainSource targets).
    /// Do not change <see cref="PoseEvaluationEvent.WorkingBones"/> here. FABRIKSolverSystem solves them in PostPhysics.
    /// </summary>
    IkTargets,

    /// <summary>
    /// After every IkTargets handler: override layers (maneuvers, attacks, turn stepping) move the targets locomotion placed.
    /// Handlers within one stage run in reflection order, so anything that must win over the gait's targets goes here.
    /// </summary>
    IkOverrides,

    /// <summary>
    /// After every IkOverrides handler: the hand layers, in one handler (HolsterSystem) so their order is fixed: the gun's
    /// grip, holsters and guard zones, then the IK side of <see cref="Priority"/> (a chosen wound press's hands go last).
    /// </summary>
    IkPriority
}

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
    public readonly Dictionary<string, Entity> Bones => SkeletonHierarchy.BoneMap(RootEntity);

    /// <summary>The baked pose for this rig, when there is one.</summary>
    public readonly BakedPose? Bake(ProtoId<PosePrototype> id) => Baked != null && Baked.TryGet(id, out var b) ? b : null;
}

using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Prototypes.Animation;

namespace Asswipe.Shared.Events.Animation;

/// <summary>
/// Layers AnimationEvaluationSystem asks for, in this order, once per rig per frame. Every subscriber filters on
/// <see cref="PoseEvaluationEvent.Stage"/>, so the layer order is fixed by the evaluator and not by subscription order.
/// </summary>
public enum PoseEvaluationStage : byte
{
    /// <summary>Movement layer on top of the base pose (ProceduralLocomotionSystem gait pose sequences).</summary>
    Locomotion,

    /// <summary>Partial overrides on top of locomotion (sneak crouch, fight strikes, hit recovery).</summary>
    Overlay,

    /// <summary>
    /// The pose is final: place IK effector targets from it (ProceduralLocomotionSystem writes FabrikChainSource targets).
    /// Do not change <see cref="PoseEvaluationEvent.WorkingBones"/> here. FABRIKSolverSystem solves them in PostPhysics.
    /// </summary>
    IkTargets,

    /// <summary>
    /// After every IkTargets handler: override layers (maneuvers, attacks, turn stepping) move the targets locomotion placed.
    /// Handlers within one stage run in reflection order, so anything that must win over the gait's targets goes here.
    /// </summary>
    IkOverrides
}

/// <summary>
/// Sent by AnimationEvaluationSystem for each <see cref="PoseEvaluationStage"/>. <see cref="WorkingBones"/> holds the
/// rig's local bone transforms by bone name (seeded from the rest pose, then base pose); handlers blend into it.
/// <see cref="Poses"/> is the shared compiled-pose cache: fetch poses by <c>ProtoId&lt;PosePrototype&gt;</c> from it.
/// </summary>
public record struct PoseEvaluationEvent(
    Entity RootEntity,
    float DeltaTime,
    PoseEvaluationStage Stage,
    PoseCache Poses,
    Dictionary<string, BonePoseSample> WorkingBones,
    IReadOnlyDictionary<string, BonePoseSample> RestPose,
    AnimationGraphPrototype? Graph);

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


using Asswipe.Engine;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Marks a rig for AnimationEvaluationSystem when it has no animation layer of its own (no AnimationComponent,
/// ProceduralLocomotion, sneak or fight layer): the rig is still re-seeded from its rest pose every frame and its pose
/// layers (flinches, ragdoll servo targets, editor previews) still run. Replaces adding an empty AnimationComponent.
/// </summary>
public struct AnimatedRigComponent : IComponent;

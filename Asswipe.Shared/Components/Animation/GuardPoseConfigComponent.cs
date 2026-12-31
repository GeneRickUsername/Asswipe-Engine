using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig holds its guard (authored in the entity prototype, <c>- type: GuardPoseConfig</c>): the unarmed guard key, the
/// spring that brings it in and out, and how far the guard's legs may lower the body. The values written here are the
/// fallbacks when a prototype leaves a field out; GuardAnimationSystem reads everything from the component.
/// </summary>
public struct GuardPoseConfigComponent : IComponent
{
    /// <summary>The default unarmed guard key: fists up in front of the face. A guard pose that keys the hips or places the feet
    /// (Atk_GuardAlt: the hips turned side-on, the feet bladed) brings those too.</summary>
    public const string DefaultPose = "Atk_Guard";

    public ProtoId<PosePrototype> Pose = DefaultPose;
    /// <summary>Guard spring: natural frequency (Hz) and damping ratio (the hands snap up, with a little give).</summary>
    public float Frequency = 7f;
    public float TransitionSeconds = 0.5f;
    public float Damping = 0.8f;
    /// <summary>The spring weight is clamped to 0..this; settled below these (weight, velocity) once the guard drops, its state is dropped.</summary>
    public float MaxWeight = 1.1f, SettleWeight = 1e-3f, SettleVelocity = 1e-2f;
    /// <summary>A weight under this blends nothing.</summary>
    public float MinBlendWeight = 0.001f;
    /// <summary>The guard's legs lower the body to stand (m): the most it is raised or lowered, and the smallest drop applied.</summary>
    public float MaxRaise = 0.1f, MaxDrop = 0.6f, MinDrop = 0.0005f;

    public GuardPoseConfigComponent() { }
}

using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>A rig's guard at runtime (GuardAnimationSystem): the spring on the guard key, what the rig wore this frame, and how far the guard's legs lowered the body.</summary>
public struct GuardPoseStateComponent : IComponent
{
    // Only pose identifiers and time persist. Both sides are evaluated against the current frame.
    [YamlIgnore] public GuardStance Current, Previous;
    [YamlIgnore] public float Transition;
    [YamlIgnore] public bool Active;
    [YamlIgnore] public float Weight;
    [YamlIgnore] public float Velocity;
    /// <summary>How much of the guard key the rig wore this frame (0..1): the stance its feet stand in.</summary>
    [YamlIgnore] public float Applied;
    /// <summary>How far (m) the guard's legs lowered the body this frame.</summary>
    [YamlIgnore] public float Height;

    public GuardPoseStateComponent() { }
}

public readonly record struct GuardStance(string? Pose, string? Legs, bool Armed, bool Mirror);

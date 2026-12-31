namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Pose-graph tuning (authored in the entity prototype, <c>- type: PoseGraphConfig</c>): how much more mass and drive a
/// heavy attack (a windup loaded from the guard) carries, the least time a pose transition takes, and how far past the
/// weapon's reach an opponent is still rolled against when a strike launches. The values written here are the fallbacks
/// when a prototype leaves a field out; PoseGraphSystem, MeleeSweepSystem and ParrySystem read them from the component.
/// </summary>
public struct PoseGraphConfigComponent : IComponent
{
    /// <summary>A heavy attack swings this much more mass.</summary>
    public float HeavyMassScale = 1.6f;
    /// <summary>A heavy attack drives this much harder into a guard.</summary>
    public float HeavyPowerScale = 1.35f;
    /// <summary>Least time (s) a pose-to-pose transition takes.</summary>
    public float MinEdgeTime = 0.02f;
    /// <summary>Reach floor (m) and slack (m) within which a launched strike rolls against its target.</summary>
    public float RollReachFloor = 1.2f, RollReachSlack = 0.8f;

    public PoseGraphConfigComponent() { }
}

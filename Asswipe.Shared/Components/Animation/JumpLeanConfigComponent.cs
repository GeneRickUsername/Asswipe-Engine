namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig leans in a jump (authored in the entity prototype, <c>- type: JumpLeanConfig</c>): forward into the travel while
/// it rises and back while it comes down. The values written here are the fallbacks when a prototype leaves a field out;
/// JumpLeanAnimationSystem reads everything from the component.
/// </summary>
public struct JumpLeanConfigComponent : IComponent
{
    /// <summary>Most the body leans into the travel at take-off and back at the end of a jump (degrees).</summary>
    public float MaxLean = 14f;
    /// <summary>Lean spring: natural frequency (Hz) and damping ratio.</summary>
    public float Frequency = 3.5f, Damping = 0.85f;
    /// <summary>Horizontal speed (m/s) under which a jump leans over the facing instead of the travel.</summary>
    public float MinTravelSpeed = 0.3f;
    /// <summary>A standing jump leans this much of the full lean; the share grows with the horizontal speed (per m/s) to <see cref="MaxTravelShare"/>.</summary>
    public float MinTravelShare = 0.35f, TravelShareSlope = 0.25f, MaxTravelShare = 1f;
    /// <summary>The vertical speed that is full lean is the jump speed, never under this (m/s).</summary>
    public float MinJumpSpeed = 1f;
    /// <summary>Spring settled below these (degrees, deg/s) once on the ground: the state is dropped. A lean under <see cref="MinApplied"/> turns nothing.</summary>
    public float SettleAngle = 0.05f, SettleVelocity = 0.05f, MinApplied = 0.01f;

    public JumpLeanConfigComponent() { }
}

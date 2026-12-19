namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// How a character finds and starts a wall run (authored in the entity prototype, <c>- type: WallRunMoveConfig</c>): the
/// timings around a run and the probe values. The run's own feel (speeds, friction, gravity) is on
/// <see cref="CombatMovementComponent"/>. The values written here are the fallbacks when a prototype leaves a field out;
/// WallRunMovementSystem reads everything from the component.
/// </summary>
public struct WallRunMoveConfigComponent : IComponent
{
    /// <summary>Seconds after a run ends before another can start.</summary>
    public float Cooldown = 0.25f;
    /// <summary>How long (s) a jump keeps its wall window open, so a jump pressed short of a wall still runs on it once the body reaches it.</summary>
    public float JumpWindow = 0.7f;
    /// <summary>A wall counts as the one a run just ended on when its normal lines up this closely (dot).</summary>
    public float SpentDot = 0.9f;
    /// <summary>The probe reaches this far past the body radius (m), scaled up by this for the seek ray (a jump a step short of the wall still reaches it).</summary>
    public float ReachPastBody = 0.9f, SeekReachScale = 1.6f;
    /// <summary>How head-on the keys or facing must be to the wall (dot), and the least approach speed (m/s) and speed into the wall (m/s) a run starts with.</summary>
    public float MinFacing = 0.35f, MinApproach = 1.5f, MinIntoSpeed = 1.2f;
    /// <summary>The kick up the wall at the start: at least and at most this speed (m/s).</summary>
    public float MinKickUp = 1.0f, MaxKickUp = 4f;
    /// <summary>A side run keeps its pace (raised to the run speed) once it moves along the wall faster than this (m/s).</summary>
    public float MinSideRun = 0.5f;

    public WallRunMoveConfigComponent() { }
}

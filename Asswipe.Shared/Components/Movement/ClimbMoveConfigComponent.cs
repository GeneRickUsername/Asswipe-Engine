namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// How a character grabs and climbs a wall (authored in the entity prototype, <c>- type: ClimbMoveConfig</c>): probe reaches,
/// the leave and kick-off speeds and the feel of the hold. The climb speed and distance are on
/// <see cref="CombatMovementComponent"/>. The values written here are the fallbacks when a prototype leaves a field out;
/// ClimbMovementSystem reads everything from the component.
/// </summary>
public struct ClimbMoveConfigComponent : IComponent
{
    /// <summary>Seconds after letting go of a wall before the hands catch one again.</summary>
    public float Cooldown = 0.35f;
    /// <summary>Grabbing: how far past the body radius (m) the chest probe reaches, and how much the keys or facing must point into the wall (dot).</summary>
    public float GrabReach = 0.45f, MinGripDot = 0.5f;
    /// <summary>Something to hold at head height: how high (m) and how far past the body radius (m) the head probe looks.</summary>
    public float HeadHeight = 1.6f, HeadReach = 0.8f;
    /// <summary>How closely a wall face must line up with the climbed one (dot of normals).</summary>
    public float MinWallNormalDot = 0.7f;
    /// <summary>The step up (m) taken when the hands catch the wall, so the feet find it.</summary>
    public float GrabLift = 0.1f;
    /// <summary>Letting go: the push off the wall (m/s); a kick-off jump keeps this share of the wall-jump out and up speeds.</summary>
    public float LeaveSpeed = 0.8f, JumpOutShare = 0.7f, JumpUpShare = 0.8f;
    /// <summary>Along the wall: the side probe's offset and extra reach (m), and the acceleration (m/s2).</summary>
    public float SideOffset = 0.4f, SideReach = 0.4f, Accel = 6f;
    /// <summary>Holding: how far past the climb distance (m) the face and head probes reach, and how fast (1/s) the body follows the face round bends.</summary>
    public float FaceReach = 0.6f, FollowRate = 12f;
    /// <summary>Down onto the floor: the probe starts this high (m) and reaches this far down (m).</summary>
    public float FloorProbeHeight = 0.3f, FloorProbeLength = 0.35f;

    public ClimbMoveConfigComponent() { }
}

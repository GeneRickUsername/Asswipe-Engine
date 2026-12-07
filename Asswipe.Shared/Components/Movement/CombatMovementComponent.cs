using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Movement;

public enum MovementMode : byte
{
    /// <summary>On a lane of the nearest LaneTrack: along-track movement, lane hops.</summary>
    Lane = 0,
    /// <summary>Inside a FreeRoamZone (or with no track at all): tank controls.</summary>
    Free,
    /// <summary>Running along a wall (side) or up it (front).</summary>
    WallRun,
    /// <summary>Off the ground: jump, fall, wall jump.</summary>
    Airborne,
    /// <summary>Locked by a ragdoll, knockdown or scripted move; movement does nothing.</summary>
    Disabled
}

/// <summary>
/// A scripted evasive move that owns the body for a moment (<see cref="CombatMovementComponent.Maneuver"/>): the movement
/// system drives its path, evasion frames and crouch target; the client's ManeuverAnimationSystem poses it.
/// </summary>
public enum Maneuver : byte
{
    None = 0,
    /// <summary>Q/E: a leap to the side (the lane on that side, or a strafe in free roam), knees tucked, evasive in the air.</summary>
    LeapLeft,
    LeapRight,
    /// <summary>F: drop low fast (ducks high attacks and head shots), then spring back up.</summary>
    QuickDuck,
    /// <summary>Backstep with crouch held: a backward roll that ends crouched.</summary>
    BackRoll,
    /// <summary>Backstep standing: a back handspring through a handstand that ends standing.</summary>
    Handstand,
}

/// <summary>What a controller (player input or AI) asks for this frame. Edge-triggered fields are cleared after use.</summary>
public struct MovementIntent
{
    /// <summary>X: along-track (lane) or turn (tank, +X = turn right). Y: lane up/down (lane) or forward/back (tank).</summary>
    public Vector2 Move;
    public bool Run;
    public bool Jump;
    /// <summary>-1 / +1 (edge): dodge leap to the left / right of the body (on lanes: to the lane on that side).</summary>
    public int Dodge;
    /// <summary>Edge: backstep (a roll if <see cref="Duck"/> is held, else a handstand).</summary>
    public bool Backstep;
    /// <summary>Edge: quick duck.</summary>
    public bool QuickDuck;
    /// <summary>Held crouch.</summary>
    public bool Duck;
}

/// <summary>
/// Character movement for the combat game (<c>- type: CombatMovement</c>), shared by the player and enemies. Lane mode on
/// a 5-lane combat plane, tank controls inside free-roam zones, jumps, wall runs and wall jumps, a crouch spring, and the
/// evasive maneuvers (dodge leaps, quick duck, back roll / handstand). CombatMovementSystem drives the transform and writes ProceduralLocomotion's MoveSpeed/MoveDirection.
/// </summary>
public struct CombatMovementComponent : IComponent
{
    /// <summary>Read keyboard input (the local player). Off: AI or script fills <see cref="Intent"/>.</summary>
    public bool PlayerControlled;
    /// <summary>
    /// Tank controls on lanes too (player characters with an aim camera): forward/back drive along the body's facing,
    /// left/right turn the body round, sidesteps hop to the lane on the body's left/right. Off: the classic side-view
    /// scheme (left/right run along the track, up/down change lane).
    /// </summary>
    public bool TankLaneControls;
    /// <summary>
    /// The body follows the character's <see cref="Asswipe.Shared.Components.Player.AimComponent"/> look (the local player
    /// with the aim camera, sent to the server as a button). Free roam: the body swings round to the look while driving,
    /// and turns on the spot once the look is more than <see cref="TurnInPlaceThreshold"/> away while standing. Lanes
    /// (side-view controls): the body faces whichever way along the track the aim points.
    /// </summary>
    [YamlIgnore] public bool FollowLook;
    /// <summary>Degrees between look and body before a standing character turns on the spot.</summary>
    public float TurnInPlaceThreshold;
    /// <summary>Degrees per second of an on-the-spot turn.</summary>
    public float TurnInPlaceRate;
    /// <summary>Degrees per second the body swings toward the look while moving.</summary>
    public float LookFollowRate;
    /// <summary>Over the shoulder (<see cref="CameraRelativeMove"/>): degrees per second the body and pelvis turn toward where they are going.</summary>
    public float MoveTurnRate;
    /// <summary>
    /// Over the shoulder while locked to the aim (aiming, guarding, swinging): the most the pelvis turns off the aim toward
    /// the way it moves (degrees). Moving more than 90 degrees away from the aim backpedals instead, the pelvis facing back
    /// toward the aim and turned up to this much the other way.
    /// </summary>
    public float MaxPelvisOffset;
    /// <summary>Backpedal speed while locked, as a share of <see cref="WalkSpeed"/> (running does not raise it).</summary>
    public float BackpedalSpeed;
    /// <summary>
    /// Free movement relative to the camera (the local player's over-the-shoulder camera, sent to the server as a button):
    /// the move keys push the character toward the camera's forward/right instead of tank turning.
    /// </summary>
    [YamlIgnore] public bool CameraRelativeMove;

    public float WalkSpeed;
    public float RunSpeed;
    public float Acceleration;
    /// <summary>Lane hop speed across the track (m/s).</summary>
    public float LaneSwitchSpeed;
    /// <summary>Tank-control turn rate (deg/s).</summary>
    public float TurnRate;
    public float JumpSpeed;
    public float Gravity;
    /// <summary>Recovery after any maneuver before the next can start (s).</summary>
    public float DashCooldown;
    /// <summary>Dodge leap: sideways distance in free roam (m; on lanes it is one lane), duration (s), apex height (m).</summary>
    public float LeapDistance;
    public float LeapTime;
    public float LeapHeight;
    /// <summary>Quick duck: duration (s) and forward slip speed (m/s).</summary>
    public float QuickDuckTime;
    public float QuickDuckSlip;
    /// <summary>Backward roll: distance (m) and duration (s).</summary>
    public float RollDistance;
    public float RollTime;
    /// <summary>Back handspring through a handstand: distance (m), duration (s), hop height (m).</summary>
    public float HandstandDistance;
    public float HandstandTime;
    public float HandstandHeight;
    /// <summary>
    /// Crouch spring (<see cref="Crouch"/>): natural frequency (Hz) and damping ratio. Below 1 it drops a little past the
    /// crouch and settles, instead of snapping linearly.
    /// </summary>
    public float CrouchFrequency;
    public float CrouchDamping;
    /// <summary>Crouch velocity added per m/s of landing speed (landings compress the knees, then spring back).</summary>
    public float LandingCompression;
    public float WallRunMinSpeed;
    public float WallRunMaxTime;
    /// <summary>Gravity multiplier while wall running (Overgrowth-style long runs need well below 1).</summary>
    public float WallRunGravityScale;
    public float WallJumpOutSpeed;
    public float WallJumpUpSpeed;
    /// <summary>Upward speed when running up a wall head-on (climb gravity is 0.4x, so ~2.5 m at 6 m/s).</summary>
    public float WallClimbSpeed;
    /// <summary>Probe distance for walls from the body centre (m).</summary>
    public float WallProbe;
    /// <summary>Highest step the character walks up without jumping (m).</summary>
    public float StepHeight;

    [YamlIgnore] public MovementIntent Intent;
    [YamlIgnore] public MovementMode Mode;
    [YamlIgnore] public int Lane;
    [YamlIgnore] public int TargetLane;
    [YamlIgnore] public Vector3 Velocity;
    [YamlIgnore] public float Yaw;
    [YamlIgnore] public bool Grounded;
    [YamlIgnore] public Vector3 WallNormal;
    [YamlIgnore] public bool WallIsFront;
    [YamlIgnore] public float WallRunTime;
    [YamlIgnore] public float DashCooldownLeft;
    /// <summary>The maneuver in progress (None when free).</summary>
    [YamlIgnore] public Maneuver Maneuver;
    [YamlIgnore] public float ManeuverTime;
    [YamlIgnore] public float ManeuverLength;
    /// <summary>Unit world direction the maneuver travels (ground plane).</summary>
    [YamlIgnore] public Vector3 ManeuverDirection;
    [YamlIgnore] public float ManeuverDistance;
    /// <summary>0 = standing .. 1 = full crouch; a spring (may overshoot slightly). Animation and speed read it.</summary>
    [YamlIgnore] public float Crouch;
    [YamlIgnore] public float CrouchVelocity;
    /// <summary>Seconds of evasion left (sidestep/backdash i-frames; the defense layer reads it).</summary>
    [YamlIgnore] public float EvadeTime;
    /// <summary>+1 / -1: which way along the track the character faces in lane mode.</summary>
    [YamlIgnore] public int Facing;
    [YamlIgnore] public bool Initialized;
    [YamlIgnore] public bool InFreeZone;
    /// <summary>
    /// +1 / -1 after running off an Arena end of a track while the along-track key that took the character there is still
    /// held: free movement treats it as "forward" (out into the arena) instead of a turn, until the key changes. 0 otherwise.
    /// </summary>
    [YamlIgnore] public int ArenaCarry;
    /// <summary>The heading (yaw) of the run off the end while <see cref="ArenaCarry"/> is set.</summary>
    [YamlIgnore] public float ArenaCarryYaw;
    /// <summary>Turning on the spot toward the look (the feet step round; see TurnStepAnimationSystem).</summary>
    [YamlIgnore] public bool TurningInPlace;

    public CombatMovementComponent()
    {
        PlayerControlled = false;
        TankLaneControls = false;
        WalkSpeed = 2.2f; RunSpeed = 5.5f; Acceleration = 30f;
        LaneSwitchSpeed = 5f;
        TurnInPlaceThreshold = 60f; TurnInPlaceRate = 270f; LookFollowRate = 420f;
        TurnRate = 240f; JumpSpeed = 5.2f; Gravity = 18f;
        MoveTurnRate = 600f; MaxPelvisOffset = 60f; BackpedalSpeed = 0.75f;
        DashCooldown = 0.2f;
        LeapDistance = 2.2f; LeapTime = 0.42f; LeapHeight = 0.55f;
        QuickDuckTime = 0.45f; QuickDuckSlip = 1.2f;
        RollDistance = 2.6f; RollTime = 0.62f;
        HandstandDistance = 2.4f; HandstandTime = 0.78f; HandstandHeight = 0.35f;
        CrouchFrequency = 3.2f; CrouchDamping = 0.55f; LandingCompression = 0.12f;
        WallRunMinSpeed = 3.5f; WallRunMaxTime = 1.1f; WallRunGravityScale = 0.15f;
        WallJumpOutSpeed = 5.5f; WallJumpUpSpeed = 5f; WallClimbSpeed = 6f;
        WallProbe = 0.75f; StepHeight = 0.35f;
        Intent = default; Mode = MovementMode.Lane; Lane = 2; TargetLane = 2; Velocity = Vector3.Zero; Yaw = 0f; Grounded = true;
        WallNormal = Vector3.Zero; WallIsFront = false; WallRunTime = 0f; DashCooldownLeft = 0f;
        Maneuver = Maneuver.None; ManeuverTime = 0f; ManeuverLength = 0f; ManeuverDirection = Vector3.Zero; ManeuverDistance = 0f;
        Crouch = 0f; CrouchVelocity = 0f; EvadeTime = 0f; Facing = 1; Initialized = false; InFreeZone = false;
        FollowLook = false; TurningInPlace = false; CameraRelativeMove = false;
    }

    public readonly bool Evading => EvadeTime > 0f;

    /// <summary>0..1 through the current maneuver.</summary>
    public readonly float ManeuverProgress => ManeuverLength > 0f ? Math.Clamp(ManeuverTime / ManeuverLength, 0f, 1f) : 0f;

    /// <summary>Low enough to duck high attacks (held crouch past half way, a quick duck, or a roll).</summary>
    public readonly bool IsLow => Crouch > 0.5f || Maneuver is Maneuver.QuickDuck or Maneuver.BackRoll;
}

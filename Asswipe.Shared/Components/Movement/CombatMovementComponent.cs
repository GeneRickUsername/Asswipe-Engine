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
    /// <summary>
    /// F: a duck played as a pose sequence (current pose, crouch, down on the hands and up off the face, crouch, current
    /// pose): low under high attacks and head shots for most of it.
    /// </summary>
    QuickDuck,
    /// <summary>Backstep: a quick, low hop backwards (crouched or not); the feet reach for the ground with IK and plant on landing.</summary>
    BackLeap,
    /// <summary>
    /// A low ground roll (Overgrowth-style): Ctrl pressed while running (or Q / E while crouched, to the side). One full
    /// turn along the ground at the current speed; holding Ctrl through the end comes out of it in a crouch (sneak),
    /// otherwise standing. Posed from two keyframes, an over-the-head tuck and a side tuck, mixed by the roll's angle to the
    /// body, with the tucked body kept on the floor.
    /// </summary>
    Roll,
    /// <summary>
    /// Ctrl pressed in the air: a flip (forward over the head the way it is going, or to the side), with extra air control
    /// to adjust the landing. It finishes upright for a landing on the feet (crouched if Ctrl is still held); touching down
    /// mid-turn finishes the turn as a ground roll.
    /// </summary>
    AirFlip,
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
    /// <summary>Edge: backstep (always a back leap; rolling is the Roll key's).</summary>
    public bool Backstep;
    /// <summary>Edge: quick duck.</summary>
    public bool QuickDuck;
    /// <summary>Held crouch.</summary>
    public bool Duck;
    /// <summary>
    /// Ctrl (held), Overgrowth-style: pressed while running, a ground roll; held while standing or walking, a crouch (sneak
    /// when moving); pressed in the air, a flip; held through a roll's end or a landing, come out crouched; pressed (or any
    /// movement) while knocked down, pop back up and roll clear.
    /// </summary>
    public bool Roll;
    /// <summary>Edge: drop one stance tier (crouch -> hands and knees -> prone). Jump climbs back up one tier.</summary>
    public bool StanceDown;
}

/// <summary>
/// Character movement for the combat game (<c>- type: CombatMovement</c>), shared by the player and enemies. Lane mode on
/// a 5-lane combat plane, tank controls inside free-roam zones, jumps, wall runs and wall jumps, a crouch spring, and the
/// evasive maneuvers (dodge leaps, quick duck, rolls, back leap). CombatMovementSystem drives the transform and writes ProceduralLocomotion's MoveSpeed/MoveDirection.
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
    /// <summary>Braking rate on the ground (m/s^2) when the wanted speed is lower than the current one: a smooth slow-down to a stop.</summary>
    public float Deceleration;
    /// <summary>Seconds from walking pace to full run speed with run held (the run builds up instead of starting at full speed).</summary>
    public float RunRampTime;
    /// <summary>Seconds for the run build-up to drain back to walking pace once run is released or the character stops.</summary>
    public float RunRampDownTime;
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
    /// <summary>Back leap: distance (m), apex height (m) and how long the feet stay planted after landing (s).</summary>
    public float BackLeapDistance;
    public float BackLeapHeight;
    public float BackLeapSettle;
    /// <summary>Ball roll: slowest rolling speed (m/s), fastest, and how fast speed above the slowest bleeds off (m/s^2).</summary>
    public float RollMinSpeed;
    public float RollMaxSpeed;
    public float RollFriction;
    /// <summary>
    /// A ground roll keeps turning while it would still be at least this fast (m/s) at the end of the next turn: a roll out
    /// of a run or a fall carries on over the shoulder until the speed has bled off, instead of standing up mid-slide.
    /// </summary>
    public float RollContinueSpeed;
    /// <summary>Radius of the tucked body (m): the turn rate is speed / radius, like a ball.</summary>
    public float RollRadius;
    /// <summary>Degrees either side of upright where a released roll may come out into a crouch.</summary>
    public float RollExitWindow;
    /// <summary>Ground speed (m/s) above which Ctrl rolls instead of crouching ("running").</summary>
    public float RollRunSpeed;
    /// <summary>Air flip: seconds for the full turn, and extra air steering during it (m/s^2).</summary>
    public float FlipTime;
    public float FlipAirControl;
    /// <summary>
    /// Air flip anticipation (back-ease overshoot, ~1.7 = a dip of about 18 deg backwards): the flip winds up against its
    /// turn before easing into it, then eases out toward the landing. 0 = no wind-up.
    /// </summary>
    public float FlipAnticipation;
    /// <summary>
    /// Ground roll ease (0..1): how much the turn eases in and out (0 = constant turn rate, 1 = smoothstep). The roll's
    /// ground speed also eases from the roll speed to the exit speed (run, or sneak with Ctrl held) over its last stretch.
    /// </summary>
    public float RollEase;
    /// <summary>Seconds a knocked-down character must be down before the roll / movement keys pop it back up.</summary>
    public float QuickGetUpDelay;
    /// <summary>
    /// Stance tiers below the crouch: the low spring (<see cref="Low"/>) natural frequency (Hz), and the top speeds on hands
    /// and knees and flat on the belly (m/s).
    /// </summary>
    public float LowFrequency;
    /// <summary>Damping ratio of the low spring (below 1 it settles with a little follow-through).</summary>
    public float LowDamping;
    public float CrawlSpeed;
    public float ProneSpeed;
    /// <summary>Body mass (kg): leaps, jumps and back leaps add their take-off impulse to the velocity (dv = J / m).</summary>
    public float Mass;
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
    /// <summary>0 walking pace .. 1 full run: the run build-up (<see cref="RunRampTime"/>).</summary>
    [YamlIgnore] public float RunRamp;
    /// <summary>A back leap's air time (s); its maneuver length is this plus <see cref="BackLeapSettle"/>.</summary>
    [YamlIgnore] public float ManeuverAirTime;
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
    /// <summary>Ball roll: degrees turned so far (0 upright, 360 upright again after one full turn).</summary>
    [YamlIgnore] public float RollAngle;
    /// <summary>Ball roll: direction relative to the body (radians; 0 = forward over the head, +90 deg = to the body's left).</summary>
    [YamlIgnore] public float RollHeading;
    /// <summary>Ball roll: rolling speed (m/s).</summary>
    [YamlIgnore] public float RollSpeed;
    /// <summary>Ball roll / air flip: linear progress through the turn (0..1); <see cref="RollAngle"/> is its eased curve.</summary>
    [YamlIgnore] public float RollPhase;
    /// <summary>Ball roll: seconds the turn takes, fixed at the start from the roll speed (speed / radius, at least 650 deg/s).</summary>
    [YamlIgnore] public float RollDuration;
    /// <summary>This turn of the roll is followed by another (no ease-out, no opening up at its end).</summary>
    [YamlIgnore] public bool RollContinues;
    /// <summary>A continuing turn's end slope: this turn's length over the next one's, so the turn rate meets the next turn's.</summary>
    [YamlIgnore] public float RollEndSlope;
    /// <summary>This turn follows another (no ease-in at its start).</summary>
    [YamlIgnore] public bool RollContinued;
    /// <summary>Ball roll: the key that keeps it going is still held.</summary>
    [YamlIgnore] public bool RollHeld;
    /// <summary>Ball roll started from a crouch (Q / E).</summary>
    [YamlIgnore] public bool RollFromCrouch;
    /// <summary>Knocked down: the player asked to get up (roll key, jump or a movement key held). HitReactionSystem reads it.</summary>
    [YamlIgnore] public bool GetUpRequested;
    /// <summary>Knocked down: the movement keys held, for the roll out of the get-up (intent space: X right, Y forward).</summary>
    [YamlIgnore] public Vector2 GetUpMove;
    /// <summary>Set by a quick get-up: roll clear (the way <see cref="GetUpMove"/> pushed, else backwards) once back on the feet.</summary>
    [YamlIgnore] public bool PendingRoll;
    /// <summary>0 = standing .. 1 = full crouch; a spring (may overshoot slightly). Animation and speed read it.</summary>
    [YamlIgnore] public float Crouch;
    [YamlIgnore] public float CrouchVelocity;
    /// <summary>
    /// Landing compression still to be fed into the crouch spring (crouch velocity units). A landing queues it and
    /// <see cref="LandingPulseTime"/> spreads it out, so the knees bend through the spring instead of jumping in one frame.
    /// </summary>
    [YamlIgnore] public float LandingPending;
    /// <summary>Seconds over which a landing's compression is pushed into the crouch spring.</summary>
    public float LandingPulseTime;
    /// <summary>
    /// Stance tier chosen with StanceDown / Jump: 0 standing (crouch key still crouches), 1 crouched, 2 on hands and knees,
    /// 3 prone. The body follows it continuously through <see cref="Stance"/>.
    /// </summary>
    [YamlIgnore] public int StanceLevel;
    /// <summary>0 crouched .. 1 ducked (down on the hands) .. 2 prone: a spring toward StanceLevel - 1 that only moves once the
    /// crouch is in (going down) and must be back at 0 before the crouch lets go (going up).</summary>
    [YamlIgnore] public float Low;
    [YamlIgnore] public float LowVelocity;
    /// <summary>
    /// Timed get-up in progress (after a ragdoll, a collapse or a faint): 3 lying prone, 2 up onto the hands (the duck /
    /// get-up pose), 1 crouched, 0 none. The stance chain carries the body through each stage with its springs.
    /// </summary>
    [YamlIgnore] public int GetUpStage;
    /// <summary>Seconds spent in the current get-up stage.</summary>
    [YamlIgnore] public float GetUpTime;
    /// <summary>The get-up's moving low-spring target: it eases toward each stage instead of stepping, so each push starts gently.</summary>
    [YamlIgnore] public float GetUpLowTarget;
    /// <summary>Get-up dwell times (s): lying, on the hands, crouched (each after the springs have arrived).</summary>
    public float GetUpProneHold, GetUpDuckHold, GetUpCrouchHold;
    /// <summary>Low-spring frequency (Hz) while getting up: slower than <see cref="LowFrequency"/>, the push up off the belly is effortful.</summary>
    public float GetUpLowFrequency;
    /// <summary>How fast (tiers per second) the get-up's target moves from one stage to the next.</summary>
    public float GetUpRate;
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
    /// <summary>Seconds spent falling (airborne and descending faster than 1 m/s); 0 on the ground.</summary>
    [YamlIgnore] public float FallTime;
    /// <summary>The heading (yaw) of the run off the end while <see cref="ArenaCarry"/> is set.</summary>
    [YamlIgnore] public float ArenaCarryYaw;
    /// <summary>Turning on the spot toward the look (the feet step round; see TurnStepAnimationSystem).</summary>
    [YamlIgnore] public bool TurningInPlace;

    public CombatMovementComponent()
    {
        PlayerControlled = false;
        TankLaneControls = false;
        WalkSpeed = 2.2f; RunSpeed = 5.5f; Acceleration = 30f; Deceleration = 7f; RunRampTime = 1.5f; RunRampDownTime = 0.8f;
        LaneSwitchSpeed = 5f;
        TurnInPlaceThreshold = 60f; TurnInPlaceRate = 270f; LookFollowRate = 420f;
        TurnRate = 240f; JumpSpeed = 5.2f; Gravity = 18f;
        MoveTurnRate = 600f; MaxPelvisOffset = 60f; BackpedalSpeed = 0.75f;
        DashCooldown = 0.2f;
        LeapDistance = 2.2f; LeapTime = 0.42f; LeapHeight = 0.55f;
        QuickDuckTime = 1.1f; QuickDuckSlip = 0.5f;
        BackLeapDistance = 1.6f; BackLeapHeight = 0.3f; BackLeapSettle = 0.22f;
        RollMinSpeed = 3.0f; RollMaxSpeed = 7.5f; RollFriction = 1.5f; RollContinueSpeed = 4.5f; RollRadius = 0.45f; RollExitWindow = 18f; Mass = 75f;
        RollRunSpeed = 2.6f; FlipTime = 0.9f; FlipAirControl = 6f; QuickGetUpDelay = 0.45f; FlipAnticipation = 1.7f; RollEase = 0.6f;
        LowFrequency = 1.6f; LowDamping = 0.8f; GetUpProneHold = 0.35f; GetUpDuckHold = 0.25f; GetUpCrouchHold = 0.2f; GetUpLowFrequency = 1.15f; GetUpRate = 1.6f; CrawlSpeed = 0.9f; ProneSpeed = 0.45f;
        CrouchFrequency = 3.2f; CrouchDamping = 0.55f; LandingCompression = 0.6f; LandingPulseTime = 0.09f;
        WallRunMinSpeed = 3.5f; WallRunMaxTime = 1.1f; WallRunGravityScale = 0.15f;
        WallJumpOutSpeed = 5.5f; WallJumpUpSpeed = 5f; WallClimbSpeed = 6f;
        WallProbe = 0.75f; StepHeight = 0.35f;
        Intent = default; Mode = MovementMode.Lane; Lane = 2; TargetLane = 2; Velocity = Vector3.Zero; RunRamp = 0f; ManeuverAirTime = 0f; Yaw = 0f; Grounded = true;
        WallNormal = Vector3.Zero; WallIsFront = false; WallRunTime = 0f; DashCooldownLeft = 0f;
        Maneuver = Maneuver.None; ManeuverTime = 0f; ManeuverLength = 0f; ManeuverDirection = Vector3.Zero; ManeuverDistance = 0f;
        Crouch = 0f; CrouchVelocity = 0f; EvadeTime = 0f; Facing = 1; Initialized = false; InFreeZone = false;
        FollowLook = false; TurningInPlace = false; CameraRelativeMove = false;
    }

    public readonly bool Evading => EvadeTime > 0f;

    /// <summary>
    /// Continuous stance: 0 standing, 1 crouched, 2 on hands and knees, 3 prone. Whole numbers are the tiers; the fractions
    /// between them are the transitions (0 -> 1 crouching down, 1 -> 2 down onto the hands or getting up off them, 2 -> 3
    /// lying flat). Animation picks each tier's walk cycle and blends between neighbouring tiers by the fraction.
    /// </summary>
    public readonly float Stance => Math.Clamp(Crouch, 0f, 1f) + Math.Clamp(Low, 0f, 2f);

    /// <summary>0..1 through the current maneuver.</summary>
    public readonly float ManeuverProgress => ManeuverLength > 0f ? Math.Clamp(ManeuverTime / ManeuverLength, 0f, 1f) : 0f;

    /// <summary>Low enough to duck high attacks (held crouch past half way, a quick duck, or a roll).</summary>
    public readonly bool IsLow => Crouch > 0.5f || Maneuver is Maneuver.QuickDuck or Maneuver.Roll;

    /// <summary>Ball rolling along the ground.</summary>
    public readonly bool IsRolling => Maneuver is Maneuver.Roll or Maneuver.AirFlip;
}

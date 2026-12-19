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
    Disabled,
    /// <summary>Hanging from a ledge by the hands (Overgrowth's ledge grab): shimmy along it, climb up, or drop.</summary>
    LedgeHang,
    /// <summary>Pulling up over a ledge onto its top (a scripted path; ends standing on top).</summary>
    LedgeClimb,
    /// <summary>Holding a wall with the block / climb button: hands and feet on it, moving up, down and along it.</summary>
    Climb
}

/// <summary>Which way a ragdoll came to rest, which picks the get-up key (<see cref="CombatMovementComponent.GetUpKind"/>).</summary>
public enum GetUpKind : byte
{
    None = 0,
    /// <summary>Hips facing the floor: up from hands and knees.</summary>
    FaceDown,
    /// <summary>Hips facing the sky: sit up, then up onto the feet.</summary>
    FaceUp
}

/// <summary>
/// A scripted evasive move that owns the body for a moment (<see cref="CombatMovementComponent.Maneuver"/>): the movement
/// system drives its path, evasion frames and crouch target; the client's ManeuverAnimationSystem poses it.
/// </summary>
public enum Maneuver : byte
{
    None = 0,
    /// <summary>
    /// A low ground roll (Overgrowth-style): Ctrl pressed while running, rolling the way the keys push (or the way the
    /// body is going). One or more turns along the ground at the current speed; holding Ctrl through the end comes out of it in a crouch (sneak),
    /// otherwise standing. Posed from two keyframes, an over-the-head tuck and a side tuck, mixed by the roll's angle to the
    /// body, with the tucked body kept on the floor.
    /// </summary>
    Roll,
    /// <summary>
    /// Ctrl pressed in the air: a flip in the direction the keys push (forward, back, to either side or anything between;
    /// with no key, the way it is flying), with extra air control to adjust the landing. It winds up (anticipation), spins
    /// tucked into the Flip pose, then slows as it opens back out into the jump pose. It finishes upright for a landing on the feet (crouched if Ctrl is still held); touching down
    /// mid-turn finishes the turn as a ground roll.
    /// </summary>
    AirFlip,
    /// <summary>
    /// The combat leap: space with a side key in a fight, a quick hop to that side that gets out of a lost bind or
    /// away from a blow. It is the player's own move, with evasion frames, and a short recovery after it.
    /// </summary>
    Leap,
}

/// <summary>What a controller (player input or AI) asks for this frame. Edge-triggered fields are cleared after use.</summary>
public struct MovementIntent
{
    /// <summary>X: along-track (lane) or turn (tank, +X = turn right). Y: lane up/down (lane) or forward/back (tank).</summary>
    public Vector2 Move;
    public bool Run;
    public bool Jump;
    /// <summary>Held crouch.</summary>
    public bool Duck;
    /// <summary>
    /// Ctrl (held), Overgrowth-style: pressed while running, a ground roll; held while standing or walking, a crouch (sneak
    /// when moving); pressed in the air, a flip; held through a roll's end or a landing, come out crouched; pressed (or any
    /// movement) while knocked down, pop back up and roll clear.
    /// </summary>
    public bool Roll;
    /// <summary>Block / climb held (right mouse): at a wall the hands grab it and the body climbs; elsewhere it guards.</summary>
    public bool Grip;
}

/// <summary>
/// Character movement for the combat game (<c>- type: CombatMovement</c>), shared by the player and enemies. Lane mode on
/// a 5-lane combat plane, tank controls inside free-roam zones, jumps, wall runs and wall jumps, a crouch spring, and the
/// Overgrowth-style rolls and air flips. CombatMovementSystem drives the transform and writes ProceduralLocomotion's MoveSpeed/MoveDirection.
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

    /// <summary>
    /// Overgrowth-style movement (the player): the keys are an acceleration relative to the camera, applied to the velocity
    /// and nothing else; the body faces the way it is actually going (sliding along a wall it turns along the wall, not
    /// into it) and tilts into its acceleration (<see cref="Tilt"/>). Lanes are ignored: always free movement.
    /// </summary>
    public bool VelocityFacing;
    /// <summary>Degrees per second the body turns toward its velocity (<see cref="VelocityFacing"/>).</summary>
    public float FacingTurnRate;
    /// <summary>Ground speed (m/s) below which the facing holds still instead of chasing a tiny velocity.</summary>
    public float FacingMinSpeed;
    /// <summary>Acceleration tilt: degrees of lean per m/s^2 of horizontal acceleration, and the most it leans.</summary>
    public float TiltPerAcceleration;
    public float MaxTilt;
    /// <summary>Tilt spring: natural frequency (Hz) and damping ratio (below 1 it rocks back a little after a stop).</summary>
    public float TiltFrequency;
    public float TiltDamping;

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
    /// <summary>The combat leap: how long it takes (s), how far it goes (m) and the recovery before another move (s).</summary>
    public float LeapTime, LeapDistance, LeapRecover;
    /// <summary>How high (m) a leap lifts the body.</summary>
    public float LeapHeight;
    /// <summary>Set by the combat system while the fighter is in a fight (swinging, guarding, bound): no acceleration tilt, and space with a side key leaps.</summary>
    [YamlIgnore] public bool InCombat;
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
    /// <summary>Body mass (kg): leaps, jumps and back leaps add their take-off impulse to the velocity (dv = J / m).</summary>
    public float Mass;
    /// <summary>
    /// Crouch spring (<see cref="Crouch"/>): natural frequency (Hz) and damping ratio. Below 1 it drops a little past the
    /// crouch and settles, instead of snapping linearly.
    /// </summary>
    public float CrouchFrequency;
    public float CrouchDamping;
    /// <summary>Crouch-spring velocity added per m/s of landing speed (1/s per m/s): a landing kicks the 1D stand/crouch
    /// spring toward crouched, the knees give, and it springs back up.</summary>
    public float LandingCompression;
    public float WallRunMinSpeed;
    /// <summary>
    /// Deceleration along the wall while wall running (m/s^2). Wall runs have no time limit: they last as long as their
    /// momentum does, slowed by this and by gravity (which comes back as the run slows), and end when it runs out.
    /// </summary>
    public float WallRunFriction;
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
    /// <summary>
    /// How close the body centre may come to a wall (m). It is pushed back out to this every step, in every direction, so
    /// the shoulders, arms and knees never end up inside a wall however the body comes at it.
    /// </summary>
    public float WallClearance;
    /// <summary>Distance the body centre is held from the wall while wall running (m): the feet reach the wall below it.</summary>
    public float WallRunDistance;
    /// <summary>
    /// Climbing (hold block / climb at a wall): speed on the wall (m/s) and the distance the body centre is held from it (m).
    /// The keys move the body up, down and along the wall; at the top it pulls up over the edge.
    /// </summary>
    public float ClimbSpeed;
    public float ClimbDistance;
    /// <summary>Gravity multiplier running straight up a wall (side runs use <see cref="WallRunGravityScale"/>, between blend).</summary>
    public float WallClimbGravityScale;
    /// <summary>How much of the speed into the wall turns into speed up it when a wall run starts (head-on = straight up).</summary>
    public float WallRunRedirect;
    /// <summary>
    /// Ledge grab (Overgrowth, <i>Animation Bootcamp</i> 11:37): in the air against a wall whose top is within reach, the
    /// hands catch the edge. One keyframe (Ledge_Hang); the hands, the shimmy along the edge and the pull-up are IK.
    /// </summary>
    public bool LedgeGrab;
    /// <summary>Lowest and highest ledge top the hands catch (m above the feet).</summary>
    public float LedgeMinHeight;
    public float LedgeMaxHeight;
    /// <summary>Ledge top above the feet while hanging (arms up). A lower ledge is climbed straight away (a mantle).</summary>
    public float HangHeight;
    /// <summary>Sideways speed along the ledge (m/s).</summary>
    public float ShimmySpeed;
    /// <summary>Seconds to pull up from the hang onto the top.</summary>
    public float ClimbTime;
    /// <summary>Get-up from a ragdoll: seconds lying in the get-up key while the ragdoll blends out, then seconds turning up
    /// off the floor into the crouch (the crouch spring stands the body after).</summary>
    public float GetUpHold;
    public float GetUpRise;
    /// <summary>Share of the rise (face-down or face-up key into the crouch) at which the crouch spring lets go and the body
    /// springs up to standing, overlapping the end of the rise (0.8 = at 80%).</summary>
    public float GetUpSpringAt;
    /// <summary>Upward push given to the crouch spring when it lets go after a get-up (crouch units per second).</summary>
    public float GetUpSpringKick;
    /// <summary>Stiffness of the crouch spring (Hz) while it stands the body up out of a get-up: softer than the crouch's
    /// own, so the body rises at a body's pace and settles with a little bounce.</summary>
    public float GetUpStandFrequency;

    [YamlIgnore] public MovementIntent Intent;
    [YamlIgnore] public MovementMode Mode;
    [YamlIgnore] public int Lane;
    [YamlIgnore] public int TargetLane;
    [YamlIgnore] public Vector3 Velocity;
    /// <summary>0 walking pace .. 1 full run: the run build-up (<see cref="RunRampTime"/>).</summary>
    [YamlIgnore] public float RunRamp;
    [YamlIgnore] public float Yaw;
    [YamlIgnore] public bool Grounded;
    [YamlIgnore] public Vector3 WallNormal;
    [YamlIgnore] public bool WallIsFront;
    [YamlIgnore] public float WallRunTime;
    /// <summary>
    /// Wall run direction in the wall plane: 0 along it (left or right), 1 straight up. Set from the run's velocity each
    /// step; above ~0.55 the body faces the wall (<see cref="WallIsFront"/>).
    /// </summary>
    [YamlIgnore] public float WallVertical;
    /// <summary>Off a wall run that ran out of momentum: the body keeps the facing it had on the wall (it does not swing
    /// round to its velocity) until it lands, catches a ledge or runs again.</summary>
    [YamlIgnore] public bool HoldFacing;

    /// <summary>Within this distance (m) of another character the body turns to face them (a target override on the
    /// facing; the keys still move it). 0 = off.</summary>
    public float FaceTargetRange = 2.5f;
    /// <summary>Within this distance (m), a character in front draws the head's look to their head. 0 = off.</summary>
    public float LookTargetRange = 5f;
    /// <summary>How fast the body turns to a face target (1/s, eased).</summary>
    public float FaceTargetTurn = 8f;
    /// <summary>Above this ground speed (m/s) the body stops squaring up and faces where it runs (running past or fleeing).</summary>
    public float FaceTargetMaxSpeed = 4f;
    /// <summary>How far the combat stance bends the knees (crouch spring target, 0..1) while squared up.</summary>
    public float CombatStanceCrouch = 0.2f;
    /// <summary>Set each frame: the target override is on (on the feet, near a character, below the speed limit, no
    /// maneuver, not on a wall). The pelvis points at the target, the camera look and velocity facing yield, and the body
    /// takes the combat stance.</summary>
    [YamlIgnore] public bool SquaredUp;
    /// <summary>Set each frame by KnockoutSystem: how woozy the character is (0..1). It drops the combat stance, takes the
    /// feet off the keys toward <see cref="StumbleVelocity"/> by that much, and bends the knees by <see cref="WoozyCrouch"/>.</summary>
    [YamlIgnore] public float Woozy;
    /// <summary>World ground velocity (m/s) the stumbling feet take while woozy (catching the sway).</summary>
    [YamlIgnore] public Vector3 StumbleVelocity;
    /// <summary>Extra crouch spring target while woozy (the knees going).</summary>
    [YamlIgnore] public float WoozyCrouch;
    /// <summary>Extra body lean (degrees, body frame: X forward, Y left) on top of the acceleration tilt (the woozy sway).</summary>
    [YamlIgnore] public Vector2 LeanOffset;
    /// <summary>Set each frame by the body (LimbConditionSystem): the share of the walk and run speed the legs and pain
    /// allow (1 = all of it).</summary>
    [YamlIgnore] public float SpeedFactor = 1f;
    /// <summary>Set each frame by BalanceSystem: a recovery step's velocity (across the ground) and how much it overrides
    /// the keys (0..1), so the feet step under a centre of mass that was pushed off them.</summary>
    [YamlIgnore] public Vector3 RecoverVelocity;
    [YamlIgnore] public float RecoverWeight;
    /// <summary>Set each frame by BalanceSystem: the body's lean (degrees, body frame like <see cref="LeanOffset"/>) from
    /// being pushed off balance and leaning back against it.</summary>
    [YamlIgnore] public Vector2 BalanceLean;
    /// <summary>Extra crouch (0..1) from the body: the knees sagging under pain, a hurt leg buckling.</summary>
    [YamlIgnore] public float BodyCrouch;
    /// <summary>Set by ClinchSystem: an offset (m, across the ground) the clinch holds the body at, sideways from the
    /// opponent, and the bladed turn of the facing (radians) while clinched.</summary>
    [YamlIgnore] public Vector3 ClinchShift;
    [YamlIgnore] public float ClinchYaw;
    /// <summary>Bumper radius multiplier while clinched (tighter: the two stand closer than the stance would).</summary>
    [YamlIgnore] public float BumperScale = 1f;
    /// <summary>How far the wielded weapon reaches past the hand (m), set by the combat layer; the character's bumper grows
    /// with it (see <c>CombatMovementSystem.BumperWeaponShare</c>) so a long blade keeps its wielder's neighbours out of its arc.</summary>
    [YamlIgnore] public float WeaponBumperReach;
    /// <summary>Set by the combat layer while a strike is out (active, recovering, bound): the facing is committed to it
    /// and squaring up doesn't turn the body after an opponent who moves off the line.</summary>
    [YamlIgnore] public bool Committed;
    /// <summary>Running into a wall faster than this (m/s of speed lost to it) throws the body into the ragdoll. Mid air
    /// roll any hit does. 0 = off.</summary>
    public float CrashSpeed = 8f;
    /// <summary>Set by the movement when the body slams into something (see <see cref="CrashSpeed"/>); the fall system
    /// consumes it and ragdolls the body at <see cref="CrashVelocity"/> until it gets up or rolls out.</summary>
    [YamlIgnore] public bool Crashed;
    [YamlIgnore] public Vector3 CrashVelocity;
    /// <summary>The surface the crash hit: its normal (out of it) and the velocity the body carried into it, so the fall
    /// system can take the hit as a ragdoll impact (damage from the speed along the normal, the mark on the skin).</summary>
    [YamlIgnore] public Vector3 CrashNormal;
    [YamlIgnore] public Vector3 CrashImpactVelocity;
    /// <summary>An air roll that touches down mid-turn is a crash too: the body hits the ground as a ragdoll would and
    /// goes into the ragdoll (off: it lands into a ground roll). A ground roll carried off a step (see
    /// <see cref="FlipFromRoll"/>) still lands into a roll.</summary>
    public bool AirRollLandingCrashes = true;
    /// <summary>The air roll is a ground roll that went over an edge (not one started in the air).</summary>
    [YamlIgnore] public bool FlipFromRoll;
    /// <summary>Set each frame by TargetAwarenessSystem: the character to face (their feet) and the head to look at.</summary>
    [YamlIgnore] public bool HasFaceTarget;
    /// <summary>The face target is a living body that is down (ragdolled): <see cref="FaceTarget"/> is where it lies.</summary>
    [YamlIgnore] public bool FaceTargetDown;
    [YamlIgnore] public Entity FaceTargetEntity;
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> FaceTarget;
    [YamlIgnore] public bool HasLookTarget;
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> LookTarget;
    /// <summary>Climbing: velocity on the wall (x along it to the body's right, y up, m/s) and distance climbed along each (m)
    /// (the hands' and feet's surveyor wheels).</summary>
    [YamlIgnore] public Vector2 ClimbVelocity;
    [YamlIgnore] public Vector2 ClimbTravel;
    /// <summary>Get-up in progress (None otherwise) and seconds since it began.</summary>
    [YamlIgnore] public GetUpKind GetUpKind;
    [YamlIgnore] public float GetUpTime;
    /// <summary>Get-up progress off the floor: 0 lying in the get-up key, 1 up in the crouch.</summary>
    /// <summary>On the way up off the floor (lying in the get-up key, turning up, or held in the crouch before the stand).</summary>
    public readonly bool GettingUp => GetUpKind != GetUpKind.None || GetUpSpring;
    public readonly float GetUpRiseProgress => GetUpKind == GetUpKind.None ? 1f : Math.Clamp((GetUpTime - GetUpHold) / MathF.Max(0.05f, GetUpRise), 0f, 1f);
    /// <summary>Ledge: top above the feet (m) when the hang or climb began.</summary>
    [YamlIgnore] public float LedgeHeight;
    /// <summary>Ledge: horizontal distance from the body centre to the face (m), along -<see cref="WallNormal"/>.</summary>
    [YamlIgnore] public float LedgeDistance;
    /// <summary>Ledge: seconds in the hang or the climb.</summary>
    [YamlIgnore] public float LedgeTime;
    /// <summary>Ledge: signed distance shimmied along the edge (m, + toward the body's left); drives the hand steps.</summary>
    [YamlIgnore] public float LedgeTravel;
    /// <summary>Ledge: shimmy speed (m/s, + toward the body's left).</summary>
    [YamlIgnore] public float ShimmyVelocity;
    /// <summary>Ledge climb: height and forward distance travelled so far (m).</summary>
    [YamlIgnore] public float ClimbRise;
    [YamlIgnore] public float ClimbForward;
    /// <summary>Climb progress 0..1 (0 while hanging).</summary>
    public readonly float ClimbProgress => Mode == MovementMode.LedgeClimb ? Math.Clamp(LedgeTime / MathF.Max(0.05f, ClimbTime), 0f, 1f) : 0f;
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
    /// <summary>Seconds the crouch spring is still held down (a get-up waits out the ragdoll snapshot crouched).</summary>
    [YamlIgnore] public float CrouchHold;
    /// <summary>The crouch hold is a get-up's: when it runs out the spring gets <see cref="GetUpSpringKick"/>.</summary>
    [YamlIgnore] public bool GetUpSpring;
    /// <summary>Seconds left of the softer get-up stand (<see cref="GetUpStandFrequency"/>).</summary>
    [YamlIgnore] public float GetUpStanding;
    /// <summary>
    /// Acceleration tilt (degrees) in the body's frame: X leans forward (+) / back, Y leans to the body's left (+) / right.
    /// A spring toward <see cref="TiltPerAcceleration"/> x the horizontal acceleration, so it is reactive and settles.
    /// </summary>
    [YamlIgnore] public Vector2 Tilt;
    [YamlIgnore] public Vector2 TiltVelocity;
    /// <summary>Last step's horizontal velocity (the tilt's acceleration is its change).</summary>
    [YamlIgnore] public Vector3 LastGroundVelocity;
    /// <summary>
    /// Landing compression still to be fed into the crouch spring (crouch velocity units). A landing queues it and
    /// <see cref="LandingPulseTime"/> spreads it out, so the knees bend through the spring instead of jumping in one frame.
    /// </summary>
    [YamlIgnore] public float LandingPending;
    /// <summary>Where the crouch spring is heading this frame (0 standing, 1 crouched): what is above it is a landing's
    /// (or other kick's) give, which the animation shows even mid-stride.</summary>
    [YamlIgnore] public float CrouchRest;
    /// <summary>Seconds over which a landing's compression is pushed into the crouch spring.</summary>
    public float LandingPulseTime;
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
        DashCooldown = 0.2f; LeapTime = 0.4f; LeapDistance = 1f; LeapRecover = 0.25f; LeapHeight = 0.25f;
        RollMinSpeed = 3.0f; RollMaxSpeed = 7.5f; RollFriction = 1.5f; RollContinueSpeed = 4.5f; RollRadius = 0.45f; RollExitWindow = 18f; Mass = 75f;
        RollRunSpeed = 2.6f; FlipTime = 0.9f; FlipAirControl = 6f; QuickGetUpDelay = 0.9f; FlipAnticipation = 1.7f; RollEase = 0.6f;
        VelocityFacing = false; FacingTurnRate = 720f; FacingMinSpeed = 0.35f;
        TiltPerAcceleration = 1.6f; MaxTilt = 18f; TiltFrequency = 2.4f; TiltDamping = 0.6f;
        CrouchFrequency = 3.2f; CrouchDamping = 0.55f; LandingCompression = 3.5f; LandingPulseTime = 0f;
        WallRunMinSpeed = 3.5f; WallRunFriction = 1.3f; WallRunGravityScale = 0.15f;
        WallJumpOutSpeed = 5.5f; WallJumpUpSpeed = 5f; WallClimbSpeed = 6f;
        WallProbe = 0.75f; StepHeight = 0.35f;
        ClimbSpeed = 0.9f; ClimbDistance = 0.4f; WallClearance = 0.42f; WallRunDistance = 0.46f; WallClimbGravityScale = 0.35f; WallRunRedirect = 1.1f;
        GetUpHold = 0.75f; GetUpRise = 0.8f; GetUpSpringAt = 0.8f; GetUpSpringKick = 0.9f; GetUpStandFrequency = 1.5f;
        LedgeGrab = false; LedgeMinHeight = 1.0f; LedgeMaxHeight = 2.3f; HangHeight = 2.05f; ShimmySpeed = 1.1f; ClimbTime = 0.8f;
        Intent = default; Mode = MovementMode.Lane; Lane = 2; TargetLane = 2; Velocity = Vector3.Zero; RunRamp = 0f; Yaw = 0f; Grounded = true;
        WallNormal = Vector3.Zero; WallIsFront = false; WallRunTime = 0f; WallVertical = 0f; DashCooldownLeft = 0f;
        Maneuver = Maneuver.None; ManeuverTime = 0f; ManeuverLength = 0f; ManeuverDirection = Vector3.Zero; ManeuverDistance = 0f;
        Crouch = 0f; CrouchVelocity = 0f; EvadeTime = 0f; Facing = 1; Initialized = false; InFreeZone = false;
        FollowLook = false; TurningInPlace = false; CameraRelativeMove = false;
    }

    public readonly bool Evading => EvadeTime > 0f;

    /// <summary>0..1 through the current maneuver.</summary>
    public readonly float ManeuverProgress => ManeuverLength > 0f ? Math.Clamp(ManeuverTime / ManeuverLength, 0f, 1f) : 0f;

    /// <summary>Low enough to duck high attacks (held crouch past half way, or a roll).</summary>
    public readonly bool IsLow => Crouch > 0.5f || Maneuver is Maneuver.Roll;

    /// <summary>Ball rolling along the ground.</summary>
    public readonly bool IsRolling => Maneuver is Maneuver.Roll or Maneuver.AirFlip;
}

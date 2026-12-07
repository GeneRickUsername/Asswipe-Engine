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

/// <summary>What a controller (player input or AI) asks for this frame. Edge-triggered fields are cleared after use.</summary>
public struct MovementIntent
{
    /// <summary>X: along-track (lane) or turn (tank, +X = turn right). Y: lane up/down (lane) or forward/back (tank).</summary>
    public Vector2 Move;
    public bool Run;
    public bool Jump;
    /// <summary>-1 / +1: quick evasive hop to the lane (or strafe) on that side.</summary>
    public int Sidestep;
    public bool Backdash;
    public bool Dash;
    public bool Duck;
}

/// <summary>
/// Character movement for the combat game (<c>- type: CombatMovement</c>), shared by the player and enemies. Lane mode on
/// a 5-lane combat plane, tank controls inside free-roam zones, jumps, wall runs and wall jumps, dashes, backdashes and
/// sidesteps. CombatMovementSystem drives the transform and writes ProceduralLocomotion's MoveSpeed/MoveDirection.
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

    public float WalkSpeed;
    public float RunSpeed;
    public float Acceleration;
    /// <summary>Lane hop speed across the track (m/s).</summary>
    public float LaneSwitchSpeed;
    public float SidestepSpeed;
    public float SidestepEvadeTime;
    /// <summary>Tank-control turn rate (deg/s).</summary>
    public float TurnRate;
    public float JumpSpeed;
    public float Gravity;
    public float DashSpeed;
    public float DashTime;
    public float DashCooldown;
    public float BackdashSpeed;
    public float BackdashTime;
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
    [YamlIgnore] public float DashTimeLeft;
    [YamlIgnore] public float DashCooldownLeft;
    [YamlIgnore] public Vector3 DashDirection;
    [YamlIgnore] public float DashSpeedNow;
    /// <summary>Seconds of evasion left (sidestep/backdash i-frames; the defense layer reads it).</summary>
    [YamlIgnore] public float EvadeTime;
    /// <summary>+1 / -1: which way along the track the character faces in lane mode.</summary>
    [YamlIgnore] public int Facing;
    [YamlIgnore] public bool Initialized;
    [YamlIgnore] public bool InFreeZone;

    public CombatMovementComponent()
    {
        PlayerControlled = false;
        TankLaneControls = false;
        WalkSpeed = 2.2f; RunSpeed = 5.5f; Acceleration = 30f;
        LaneSwitchSpeed = 5f; SidestepSpeed = 11f; SidestepEvadeTime = 0.22f;
        TurnRate = 240f; JumpSpeed = 5.2f; Gravity = 18f;
        DashSpeed = 12f; DashTime = 0.18f; DashCooldown = 0.35f;
        BackdashSpeed = 9f; BackdashTime = 0.22f;
        WallRunMinSpeed = 3.5f; WallRunMaxTime = 1.1f; WallRunGravityScale = 0.15f;
        WallJumpOutSpeed = 5.5f; WallJumpUpSpeed = 5f; WallClimbSpeed = 6f;
        WallProbe = 0.75f; StepHeight = 0.35f;
        Intent = default; Mode = MovementMode.Lane; Lane = 2; TargetLane = 2; Velocity = Vector3.Zero; Yaw = 0f; Grounded = true;
        WallNormal = Vector3.Zero; WallIsFront = false; WallRunTime = 0f; DashTimeLeft = 0f; DashCooldownLeft = 0f;
        DashDirection = Vector3.Zero; DashSpeedNow = 0f; EvadeTime = 0f; Facing = 1; Initialized = false; InFreeZone = false;
    }

    public readonly bool Evading => EvadeTime > 0f;
}

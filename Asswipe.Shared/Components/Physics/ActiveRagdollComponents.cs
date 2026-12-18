using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>The joints the active-ragdoll balance drives, by the child bone of each (the pelvis is the root body).</summary>
public enum ActiveRagdollJoint : byte
{
    Pelvis,
    Spine,
    Chest,
    Neck,
    Head,
    ShoulderL,
    ElbowL,
    WristL,
    ShoulderR,
    ElbowR,
    WristR,
    HipL,
    KneeL,
    AnkleL,
    HipR,
    KneeR,
    AnkleR,
    Count
}

/// <summary>Which foot is in the air on a catch step.</summary>
public enum SwingFoot : byte
{
    None,
    Left,
    Right
}

/// <summary>
/// Pratt &amp; Goswami (2006), Section III: what the balance does about where the Capture Point is.
/// </summary>
public enum BalanceStrategy : byte
{
    /// <summary>Not balancing (animated, or down on the floor).</summary>
    Off,
    /// <summary>The Capture Point is inside the Base of Support: posture and centre-of-pressure modulation, no step.</summary>
    Posture,
    /// <summary>Outside the Base of Support but inside the swing leg's reach: one catch step onto it.</summary>
    CatchStep,
    /// <summary>Beyond a single step's reach: it keeps stepping toward it, as many steps as it takes.</summary>
    Stepping,
    /// <summary>Recovery is physically impossible: it collapses (no balance, no IK, servos all but off).</summary>
    Collapsed
}

/// <summary>
/// The Bepu bodies and joint servos of a rig's active ragdoll, by <see cref="ActiveRagdollJoint"/>, and the servo settings
/// the balance systems want this step. RagdollSystem builds the bodies and fills the handles; ImpactComplianceSystem and
/// FallAndRecoveryStateSystem set the spring frequencies and force scale; RagdollSystem applies them to each joint's
/// <c>AngularServo</c> (<c>Solver.ApplyDescription</c>) along with the pose + FABRIK target. Added at runtime.
/// </summary>
public struct ActiveRagdollRigComponent : IComponent
{
    /// <summary>The balance owns the rig (a stumble or other self-preservation is running).</summary>
    [YamlIgnore] public bool Balancing;
    /// <summary>The bodies exist and the handles below are valid this step.</summary>
    [YamlIgnore] public bool Bound;

    /// <summary>Body of each joint's child bone (the pelvis: the root body).</summary>
    [YamlIgnore] public BodyHandle[] Bodies;
    /// <summary>The joint's muscle <c>AngularServo</c> (the pelvis: the one-body upright servo).</summary>
    [YamlIgnore] public ConstraintHandle[] Servos;
    /// <summary>Which entries of <see cref="Bodies"/> / <see cref="Servos"/> exist.</summary>
    [YamlIgnore] public bool[] Has;

    /// <summary>Spring frequency (Hz) each joint's servo runs at this step.</summary>
    [YamlIgnore] public float[] Frequency;
    /// <summary>Per-joint servo force floor (N·m): a leg carrying the body's weight needs more than its own limb's mass
    /// sets (CapturePointStepSystem raises the stance leg's).</summary>
    [YamlIgnore] public float[] Support;
    /// <summary>Servo damping ratio for every joint.</summary>
    [YamlIgnore] public float DampingRatio;
    /// <summary>Scale on every servo's <c>MaximumForce</c> (0..1): near zero once it has collapsed, ramping back to get up.</summary>
    [YamlIgnore] public float ForceScale;
    /// <summary>Scale on the pelvis upright servo (0..1): softened by heavy impacts.</summary>
    [YamlIgnore] public float UprightScale;

    /// <summary>Standing measures taken when the balance starts: pelvis height over the floor, leg length (hip to ankle),
    /// arm length (shoulder to hand) and ankle height over the sole (m).</summary>
    [YamlIgnore] public float StandingPelvisHeight;
    [YamlIgnore] public float LegLength;
    [YamlIgnore] public float ArmLength;
    [YamlIgnore] public float AnkleHeight;

    public static ActiveRagdollRigComponent Create() => new()
    {
        Bodies = new BodyHandle[(int)ActiveRagdollJoint.Count],
        Servos = new ConstraintHandle[(int)ActiveRagdollJoint.Count],
        Has = new bool[(int)ActiveRagdollJoint.Count],
        Frequency = new float[(int)ActiveRagdollJoint.Count],
        Support = new float[(int)ActiveRagdollJoint.Count],
        DampingRatio = 1f,
        ForceScale = 1f,
        UprightScale = 1f
    };

    public readonly bool TryBody(ActiveRagdollJoint joint, out BodyHandle body)
    {
        body = default;
        if (!Bound || Has == null || !Has[(int)joint]) return false;
        body = Bodies[(int)joint];
        return true;
    }
}

/// <summary>A planted or swinging foot of the balance (world space, metres).</summary>
public struct BalanceFoot
{
    /// <summary>Touching the ground this step.</summary>
    public bool Contact;
    /// <summary>Where it stands (held there while it bears weight).</summary>
    public Vector3 Planted;
    /// <summary>Body position this step.</summary>
    public Vector3 Position;
    /// <summary>Seconds since it last landed.</summary>
    public float SinceLanding;
    /// <summary>Seconds since it last touched anything.</summary>
    public float AirTime;
    /// <summary>Left the ground at some point of the current swing (a dragged foot's contact isn't a landing).</summary>
    public bool Lifted;
}

/// <summary>
/// What CapturePointStepSystem measured this step and the catch step it is taking. World space, metres; "XZ" means on the
/// ground plane (perpendicular to gravity).
/// </summary>
public struct BalanceMetricsComponent : IComponent
{
    [YamlIgnore] public Vector3 CoMPosition;
    [YamlIgnore] public Vector3 CoMVelocity;
    /// <summary>Instantaneous Capture Point on the ground (Pratt &amp; Goswami, Eq. 10).</summary>
    [YamlIgnore] public Vector3 CapturePoint;
    /// <summary>Middle of the feet on the ground (the Base of Support's centre).</summary>
    [YamlIgnore] public Vector3 SupportPolygonCenter;
    /// <summary>Pelvis height over the floor as a share of its standing height.</summary>
    [YamlIgnore] public float PelvisHeightRatio;
    /// <summary>Lean of the trunk (pelvis to chest) off vertical, degrees.</summary>
    [YamlIgnore] public float PelvisTiltAngle;
    /// <summary>Recovery is still physically possible (FallAndRecoveryStateSystem).</summary>
    [YamlIgnore] public bool IsRecoverable;
    [YamlIgnore] public SwingFoot ActiveSwingFoot;

    /// <summary>Section III tier the Capture Point is in this step.</summary>
    [YamlIgnore] public BalanceStrategy Strategy;
    /// <summary>How far the Capture Point is outside the Base of Support (m; 0 inside).</summary>
    [YamlIgnore] public float CaptureError;
    /// <summary>Distance from the Capture Point to the Base of Support's centre (m).</summary>
    [YamlIgnore] public float CaptureDistance;
    /// <summary>Most a single step can reach from the stance foot (m).</summary>
    [YamlIgnore] public float StepReach;
    /// <summary>Centre-of-mass height over the floor (z0 of the pendulum), and the floor height under it.</summary>
    [YamlIgnore] public float CoMHeight;
    [YamlIgnore] public float GroundHeight;
    /// <summary>Unit up (against gravity) and gravity's magnitude.</summary>
    [YamlIgnore] public Vector3 Up;
    [YamlIgnore] public float Gravity;
    /// <summary>Pelvis angular velocity (rad/s, world).</summary>
    [YamlIgnore] public Vector3 PelvisAngularVelocity;
    /// <summary>Seconds the centre of mass has been at rest over the feet.</summary>
    [YamlIgnore] public float RestTime;
    /// <summary>Seconds since the balance started.</summary>
    [YamlIgnore] public float Time;

    [YamlIgnore] public BalanceFoot Left;
    [YamlIgnore] public BalanceFoot Right;

    /// <summary>The swing in progress: where it lifted from, where it is going (follows the Capture Point), progress 0..1 and
    /// how long the whole swing takes (s, from the distance; not a gait timer).</summary>
    [YamlIgnore] public Vector3 SwingStart;
    [YamlIgnore] public Vector3 SwingTarget;
    [YamlIgnore] public float SwingProgress;
    [YamlIgnore] public float SwingDuration;
    /// <summary>Seconds the swing has held high because the foot was still short of its target.</summary>
    [YamlIgnore] public float SwingHold;
    /// <summary>Catch steps taken in this balance (tests, debug).</summary>
    [YamlIgnore] public int Steps;
    /// <summary>Share of the leg chains the balance owns (0..1), blended over the base pose.</summary>
    [YamlIgnore] public float LegWeight;
    /// <summary>The support prism (BracingSystem): the grounded feet's footprint pushed along the opposite of the net force
    /// (gravity alone: straight up). The centre of mass is inside it or not; only inside does the body brace and damp.</summary>
    [YamlIgnore] public bool InSupport;
    /// <summary>The prism's axis (unit, pointing up and away from the push) and the CoM's smoothed horizontal acceleration.</summary>
    [YamlIgnore] public Vector3 SupportAxis;
    [YamlIgnore] public Vector3 CoMAcceleration;
    [YamlIgnore] public Vector3 PrevCoMVelocity;
    /// <summary>Where the CoM falls on the floor along the prism axis (XZ), and how far outside the footprint (m).</summary>
    [YamlIgnore] public Vector3 SupportProjection;
    [YamlIgnore] public float SupportOutside;
    /// <summary>Speed (m/s) bracing along the thighs and muscular damping took out of the CoM over the last second, and in all.</summary>
    [YamlIgnore] public float BracedSpeed;
    [YamlIgnore] public float DampedSpeed;
}

/// <summary>Where a character was last hit and how much it still hurts (ImpactComplianceSystem). Added at runtime.</summary>
public struct PainStateComponent : IComponent
{
    /// <summary>The struck body (valid while the rig has bodies) and the hit point in that body's frame.</summary>
    [YamlIgnore] public BodyHandle InjuredBody;
    [YamlIgnore] public bool HasInjuredBody;
    [YamlIgnore] public Vector3 LocalHitPoint;
    /// <summary>0..1, decays over time.</summary>
    [YamlIgnore] public float PainIntensity;
    /// <summary>The struck bone: what a free hand clutches (the wound-pressing IK) and what the spine curls toward.</summary>
    [YamlIgnore] public string ClutchingPart;
    /// <summary>The struck joint and its parents up to the pelvis: the joints that go compliant.</summary>
    [YamlIgnore] public ulong InjuredJoints;
    /// <summary>World hit point when the hit landed (before the bodies existed).</summary>
    [YamlIgnore] public Vector3 WorldHitPoint;
}

/// <summary>What one arm is doing for the balance.</summary>
public enum ArmTask : byte
{
    None,
    /// <summary>Priority 1: pressing the wound (the existing wound-pressing IK keeps the hand).</summary>
    Wound,
    /// <summary>Priority 2: reaching for, or holding, something solid.</summary>
    Grab,
    /// <summary>Priority 3: thrown out opposite the pelvis' spin (centroidal angular momentum).</summary>
    CounterBalance,
    /// <summary>Priority 3, falling: reaching for where the body will hit the ground.</summary>
    Brace
}

/// <summary>One arm's grab.</summary>
public struct ArmGrab
{
    public ArmTask Task;
    public bool IsGrabbing;
    /// <summary>The hand's hold: a <c>BallSocket</c> to a body, or a one-body linear servo to a static's point.</summary>
    public BepuPhysics.ConstraintHandle GrabConstraint;
    public bool HasConstraint;
    public Vector3 TargetWorldPoint;
    /// <summary>Strongest pull (N) the hand holds before it lets go.</summary>
    public float MaxGripForce;
    /// <summary>Share of the arm chain the balance owns (0..1), blended over the base pose.</summary>
    public float Weight;
    /// <summary>Seconds the body has been steady while holding.</summary>
    public float SteadyTime;
    /// <summary>What it reaches for: a static (the world) or a body.</summary>
    public bool TargetIsStatic;
    public BodyHandle TargetBody;
    /// <summary>The grab point in <see cref="TargetBody"/>'s frame (it moves with the body).</summary>
    public Vector3 TargetLocal;
}

/// <summary>Both arms' self-preservation state (ArmSelfPreservationSystem). Added at runtime.</summary>
public struct ArmGrabStateComponent : IComponent
{
    [YamlIgnore] public ArmGrab Left;
    [YamlIgnore] public ArmGrab Right;
    /// <summary>Torso lunge applied this step (radians about <see cref="LungeAxis"/>, world).</summary>
    [YamlIgnore] public float Lunge;
    [YamlIgnore] public Vector3 LungeAxis;
    /// <summary>Spine curl toward the wound this step (radians).</summary>
    [YamlIgnore] public float Curl;
    /// <summary>Grabs taken (tests, debug).</summary>
    [YamlIgnore] public int Grabs;
}

using System.Numerics;
using Asswipe.Shared.Animation;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// Procedural locomotion: a phase-driven stride cycle that places IK targets for the limbs (FABRIKSolverSystem solves
/// them) and, optionally, plays speed-tiered pose sequences (<see cref="Gaits"/>) through AnimationEvaluationSystem's
/// <c>PoseEvaluationEvent</c>.
///
/// Gameplay owns <see cref="MoveSpeed"/>/<see cref="MoveDirection"/>; the animation never feeds back into movement.
/// The cycle phase advances with distance travelled (one cycle = two steps of the current stride length, the
/// "locomotion wheel"), so planted feet move exactly with the ground and never slide or float.
/// </summary>
public struct ProceduralLocomotionComponent : IComponent
{
    /// <summary>Cycles per second per (m/s), used only when <see cref="SyncPhaseToGroundTravel"/> is off or no foot limb has a stride.</summary>
    public float CycleSpeed;
    public float CurrentPhase;     // [0..1)
    public Vector3 MoveDirection;  // Horizontal movement direction (normalized on use)
    public float MoveSpeed;        // Current ground speed (m/s), written by gameplay
    /// <summary>
    /// Ground distance (m) the feet covered since the last phase step, accumulated by the movement system when it feeds it
    /// (<see cref="TravelFed"/>). The surveyor wheel turns by exactly this, so the phase stays in step with the ground even
    /// when movement and animation run with different time steps (a clamped hitch frame).
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public float PendingTravel;
    [YamlDotNet.Serialization.YamlIgnore] public bool TravelFed;
    public List<ProceduralGaitLimbData> Limbs;

    /// <summary>Advance the phase by ground distance / stride instead of time * <see cref="CycleSpeed"/>.</summary>
    public bool SyncPhaseToGroundTravel;

    /// <summary>Speed tiers with pose sequences (any order; any number of poses each). Empty = IK-only locomotion.</summary>
    public List<GaitTierData> Gaits;

    /// <summary>
    /// Speed tiers played instead of <see cref="Gaits"/> while sneaking (crouched): e.g. a sneak walk and a sneak jog. The
    /// two sets crossfade by <see cref="Sneak"/>, so crouching mid-stride turns the walk into the sneak walk smoothly.
    /// Empty = the crouch pose is laid over the normal gaits.
    /// </summary>
    public List<GaitTierData> SneakGaits;

    /// <summary>
    /// Stance 2 (hands and knees): crawl tiers played over the sneak gaits by <see cref="Crawl"/>. Empty = the static
    /// crawl pose only.
    /// </summary>
    public List<GaitTierData> CrawlGaits;

    /// <summary>Stance 3 (flat on the belly): prone crawl tiers played over the crawl by <see cref="Prone"/>.</summary>
    public List<GaitTierData> ProneGaits;

    /// <summary>Curve between consecutive poses of a sequence (tiers may override it). Default Catmull-Rom.</summary>
    public PoseBlendSettings PoseBlend;

    /// <summary>
    /// Crossfade curve between speed tiers. Its Frequency/DampingRatio also drive the spring that makes the animation's
    /// speed estimate follow <see cref="MoveSpeed"/>, so tier changes ease in instead of popping.
    /// </summary>
    public PoseBlendSettings TierBlend;

    /// <summary>Overall weight of the gait pose layer (0..1).</summary>
    public float GaitWeight;

    /// <summary>Speed (m/s) below which strides and gait poses fade out towards the rest stance.</summary>
    public float IdleSpeed;

    /// <summary>0 upright .. 1 sneaking: how much <see cref="SneakGaits"/> replaces <see cref="Gaits"/>. Written by gameplay (the crouch).</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Sneak;

    /// <summary>
    /// Moving against the body's facing (backpedalling, backstepping): the gait pose sequences play in reverse, so a forward
    /// walk cycle reads as stepping back. Set by the movement system each frame.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public bool Reverse;

    /// <summary>0 crouched .. 1 on hands and knees (stance 1 -> 2): how much <see cref="CrawlGaits"/> replace the sneak gaits.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Crawl;
    /// <summary>0 on hands and knees .. 1 flat (stance 2 -> 3): how much <see cref="ProneGaits"/> replace the crawl.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Prone;

    // --- Runtime, written by ProceduralLocomotionSystem ---
    [YamlDotNet.Serialization.YamlIgnore] public float SmoothedSpeed;
    [YamlDotNet.Serialization.YamlIgnore] public float SpeedVelocity;
    [YamlDotNet.Serialization.YamlIgnore] public float StrideAmount;     // 0 idle .. 1 striding (spring)
    [YamlDotNet.Serialization.YamlIgnore] public float StrideAmountVelocity;
    [YamlDotNet.Serialization.YamlIgnore] public float StrideScale;      // tier-blended limb stride multiplier
    [YamlDotNet.Serialization.YamlIgnore] public int TierA;              // indices into Gaits (-1 = none)
    [YamlDotNet.Serialization.YamlIgnore] public int TierB;
    [YamlDotNet.Serialization.YamlIgnore] public float TierWeight;       // eased 0 = TierA .. 1 = TierB
    [YamlDotNet.Serialization.YamlIgnore] public int SneakTierA;         // indices into SneakGaits (-1 = none)
    [YamlDotNet.Serialization.YamlIgnore] public int SneakTierB;
    [YamlDotNet.Serialization.YamlIgnore] public float SneakTierWeight;
    [YamlDotNet.Serialization.YamlIgnore] public int CrawlTierA, CrawlTierB, ProneTierA, ProneTierB;
    [YamlDotNet.Serialization.YamlIgnore] public float CrawlTierWeight, ProneTierWeight;

    /// <summary>How the feet meet the world: ground under each foot, walls and steps in front of it (see <see cref="FootSurfaceSettings"/>).</summary>
    public FootSurfaceSettings Surface;

    /// <summary>Where the head looks: drives the chain ending at the head bone, if the rig has one (see <see cref="HeadLookSettings"/>).</summary>
    public HeadLookSettings Look;

    /// <summary>
    /// Centre-of-mass bounce. Each step drops the body by a ballistic amount, g * t^2 / 8 for the step time t = stride / speed,
    /// times <see cref="BounceScale"/> and capped at <see cref="BounceMax"/> (m). So slow gaits, with their long steps, bounce
    /// more, and fast runs, with short steps, flatten out. The body is lowest just after each foot contact
    /// (<see cref="BounceLag"/>, in cycles) and back at the posed height mid-step.
    /// </summary>
    public float BounceScale;
    public float BounceMax;
    public float BounceLag;
    /// <summary>The bounce applied last frame (metres, 0 or less), and its amplitude: tests, debug.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Bounce;
    [YamlDotNet.Serialization.YamlIgnore] public float BounceAmplitude;

    public ProceduralLocomotionComponent()
    {
        BounceScale = 0.5f;
        BounceMax = 0.045f;
        BounceLag = 0.05f;
        CycleSpeed = 1f;
        CurrentPhase = 0f;
        MoveDirection = Vector3.UnitZ;
        MoveSpeed = 0f;
        Limbs = new List<ProceduralGaitLimbData>();
        SyncPhaseToGroundTravel = true;
        Gaits = new List<GaitTierData>();
        SneakGaits = new List<GaitTierData>();
        Sneak = 0f;
        Reverse = false;
        SneakTierA = SneakTierB = -1;
        SneakTierWeight = 0f;
        CrawlGaits = new List<GaitTierData>();
        ProneGaits = new List<GaitTierData>();
        Crawl = Prone = 0f;
        CrawlTierA = CrawlTierB = ProneTierA = ProneTierB = -1;
        CrawlTierWeight = ProneTierWeight = 0f;
        PoseBlend = new PoseBlendSettings(PoseBlendCurve.CatmullRom);
        TierBlend = new PoseBlendSettings(PoseBlendCurve.SmoothStep) { Frequency = 1.2f, DampingRatio = 1f };
        GaitWeight = 1f;
        IdleSpeed = 0.15f;
        SmoothedSpeed = 0f;
        SpeedVelocity = 0f;
        StrideAmount = 0f;
        StrideAmountVelocity = 0f;
        StrideScale = 1f;
        TierA = -1;
        TierB = -1;
        TierWeight = 0f;
        Surface = new FootSurfaceSettings();
        Look = new HeadLookSettings();
    }
}

/// <summary>
/// Head look (<c>look:</c> on <c>ProceduralLocomotion</c>). Drives the IK chain that ends at <see cref="Bone"/> (for
/// example spine -> head), which nothing else targets. Every frame the target is placed where the animated pose already has
/// the head, moved by up to <see cref="Lean"/> toward where the character looks, with the head turned to face that way.
/// The look direction is the aim (AimComponent.Direction) when there is one, else the body's forward, limited to
/// <see cref="MaxYaw"/> / <see cref="MaxPitchUp"/> / <see cref="MaxPitchDown"/> off the body. A rig without such a chain
/// is left alone.
/// </summary>
public sealed class HeadLookSettings
{
    public bool Enabled = true;
    /// <summary>Effector bone of the chain to drive.</summary>
    public string Bone = "head";
    /// <summary>Furthest the head turns left or right of the body (degrees).</summary>
    public float MaxYaw = 70f;
    public float MaxPitchUp = 40f;
    public float MaxPitchDown = 50f;
    /// <summary>How far (m) the head moves toward the look direction, at full turn; the spine bends to carry it.</summary>
    public float Lean = 0.05f;
    /// <summary>How quickly the look follows the aim (1/s).</summary>
    public float Smoothing = 10f;
}

/// <summary>
/// Foot placement against the world (<c>surface:</c> on <c>ProceduralLocomotion</c>). Each foot target from the stride
/// cycle is probed with world ray casts:
/// <list type="bullet">
/// <item><b>Ground</b>: a ray down through the target finds the surface under the foot (steps, slopes, kerbs) within
/// <see cref="MaxStepUp"/> above and <see cref="MaxStepDown"/> below the plane the body stands on; the whole stride
/// (planted and swinging) moves up or down with it, and the foot tilts toward the surface's slope (up to <see cref="MaxTilt"/> degrees).</item>
/// <item><b>Pelvis</b>: when a foot's ground is lower than the body's, the hips drop so that leg can still reach it.</item>
/// <item><b>Walls</b>: a ray from the body's centre line out to the foot, and one along the toes, stop the foot (and
/// its toes) <see cref="WallClearance"/> short of a steep surface instead of letting it go through.</item>
/// </list>
/// Changes in height and in the wall push-back are eased (<see cref="Smoothing"/>), so a step edge does not snap.
/// </summary>
public sealed class FootSurfaceSettings
{
    public bool Enabled = true;
    /// <summary>Highest ground (m above the body's plane) a foot steps up onto; higher counts as a wall.</summary>
    public float MaxStepUp = 0.45f;
    /// <summary>Deepest ground (m below the body's plane) a foot reaches down to; deeper leaves it at the body's plane.</summary>
    public float MaxStepDown = 0.5f;
    /// <summary>Surfaces whose normal is within this many degrees of up are ground; steeper ones are walls.</summary>
    public float GroundAngle = 50f;
    /// <summary>Most the foot tilts to match a slope (degrees); 0 keeps it as posed.</summary>
    public float MaxTilt = 30f;
    /// <summary>Ankle to toe tip along the foot (m), probed for walls in front of the toes.</summary>
    public float ToeLength = 0.16f;
    /// <summary>Gap kept between the foot and a wall (m).</summary>
    public float WallClearance = 0.04f;
    /// <summary>Lower the hips so a foot can reach ground below the body's plane.</summary>
    public bool DropPelvis = true;
    /// <summary>Most the hips drop (m).</summary>
    public float MaxPelvisDrop = 0.3f;
    /// <summary>Easing rate (1/s) of height, tilt and wall changes; 0 = instant.</summary>
    public float Smoothing = 18f;
}

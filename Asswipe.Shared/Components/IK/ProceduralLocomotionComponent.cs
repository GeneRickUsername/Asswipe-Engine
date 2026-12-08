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

    public ProceduralLocomotionComponent()
    {
        CycleSpeed = 1f;
        CurrentPhase = 0f;
        MoveDirection = Vector3.UnitZ;
        MoveSpeed = 0f;
        Limbs = new List<ProceduralGaitLimbData>();
        SyncPhaseToGroundTravel = true;
        Gaits = new List<GaitTierData>();
        SneakGaits = new List<GaitTierData>();
        Sneak = 0f;
        SneakTierA = SneakTierB = -1;
        SneakTierWeight = 0f;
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
    }
}

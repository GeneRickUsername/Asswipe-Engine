using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// One speed tier of a gait (Walk, Jog, Run...): a looping pose sequence played over one locomotion cycle.
///
/// <see cref="Poses"/> may hold any number of poses. They are spaced evenly over the cycle phase [0, 1), so author them
/// in order starting at the left-foot contact; with an even count the right contact lands at index N/2, which keeps
/// tiers of different lengths (4-pose walk, 6-pose jog, 2-pose run) in step with each other and with the IK feet.
/// 0 poses = the tier adds nothing (IK only), 1 pose = a held pose.
/// </summary>
public struct GaitTierData
{
    public string Name;

    /// <summary>Ground speed (m/s) at which this tier is fully weighted. Between two tiers both are sampled and crossfaded.</summary>
    public float Speed;

    /// <summary>Multiplies every limb's StrideLength/StrideHeight while this tier is active (runs take longer strides).</summary>
    public float StrideScale;

    public List<ProtoId<PosePrototype>> Poses;

    /// <summary>Author a half stride. Repeat its keys and durations with left and right swapped.
    /// Leave off for a complete asymmetric cycle or a held pose.</summary>
    public bool Mirror;

    /// <summary>
    /// Optional per-step travel durations, one per pose: how long the cycle takes to reach each pose from the one before
    /// (relative; the cycle is still one locomotion phase, so only the ratios matter). Empty or mismatched = evenly spaced.
    /// Lets a gait linger on a contact and snap through a passing pose, like every other pose chain.
    /// </summary>
    public List<float> Durations;

    /// <summary>Use <see cref="Blend"/> instead of the component's PoseBlend between this tier's poses.</summary>
    public bool OverrideBlend;
    public PoseBlendSettings Blend;

    public GaitTierData()
    {
        Name = string.Empty;
        Speed = 0f;
        StrideScale = 1f;
        Poses = new List<ProtoId<PosePrototype>>();
        Mirror = false;
        Durations = new List<float>();
        OverrideBlend = false;
        Blend = new PoseBlendSettings(PoseBlendCurve.CatmullRom);
    }
}

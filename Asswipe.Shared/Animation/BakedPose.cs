using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// A pose solved once into a full list of (bone, transform) entries for one rig: every bone of the skeleton has a local
/// <see cref="BonePoseSample"/> (the pose's value where it drives the bone, the rest value elsewhere), with the channels
/// the pose drives and its per-bone weight. Authored effectors (<see cref="PosePrototype.Effectors"/>) are solved with
/// FABRIK while baking, so the result is plain bone transforms: blending two baked poses is a per-bone lerp/slerp, with
/// no IK target moving through the body mid-transition.
/// </summary>
public sealed class BakedPose
{
    public string Id = string.Empty;
    public int Revision;
    public BonePoseSample[] Bones = Array.Empty<BonePoseSample>();
    public PoseChannels[] Channels = Array.Empty<PoseChannels>();
    /// <summary>0..1 per bone: how much of the bone the pose owns (0 = the pose leaves it to the layers below).</summary>
    public float[] Mask = Array.Empty<float>();
    /// <summary>Effectors that were solved into the bones (tests, editor).</summary>
    public int SolvedEffectors;
    /// <summary>Worst distance (rig units) between an effector and its target after the bake.</summary>
    public float EffectorError;
    /// <summary>Revisions of the hand-shape poses baked in (a re-saved hand shape bakes the pose again).</summary>
    public int HandStamp;
    /// <summary>Finger bones a hand-shape pose set (tests, editor).</summary>
    public int HandBones;
    public float BlendDuration = 0.15f;

    private CompiledPose? _flat;

    /// <summary>
    /// The baked pose as a <see cref="CompiledPose"/>: every bone it owns (its own bone entries, the bones its effector
    /// chains solved, the baked fingers) with its channels and mask as the weight. Layers that blend compiled poses
    /// through a body mask use this, so a pose saved as overrides + chains moves the chain bones there too. Built once.
    /// </summary>
    public CompiledPose Flatten(RigSkeleton rig)
    {
        if (_flat != null) return _flat;
        int count = 0;
        for (int i = 0; i < Bones.Length && i < rig.Count; i++)
            if (Mask[i] > 0f && Channels[i] != PoseChannels.None) count++;
        var flat = new CompiledPose
        {
            Id = Id,
            BlendDuration = BlendDuration,
            Revision = Revision,
            BoneNames = new string[count],
            Samples = new BonePoseSample[count],
            Channels = new PoseChannels[count],
            Weights = new float[count]
        };
        int k = 0;
        for (int i = 0; i < Bones.Length && i < rig.Count; i++)
        {
            if (Mask[i] <= 0f || Channels[i] == PoseChannels.None) continue;
            flat.BoneNames[k] = rig.Names[i];
            flat.Samples[k] = Bones[i];
            flat.Channels[k] = Channels[i];
            flat.Weights[k] = Mask[i];
            k++;
        }
        return _flat = flat;
    }
}



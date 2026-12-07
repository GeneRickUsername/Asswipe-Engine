using System.Numerics;
using Asswipe.Shared.Components.Animation;

namespace Asswipe.Shared.Animation;

[Flags]
public enum PoseChannels : byte
{
    None = 0,
    Rotation = 1,
    Position = 2,
    Scale = 4,
    All = Rotation | Position | Scale
}

/// <summary>
/// Flat, read-only form of a <see cref="Prototypes.Animation.PosePrototype"/> built once by <see cref="PoseCache"/>
/// (or captured from a live skeleton). Parallel arrays indexed by bone, no per-frame allocation or YAML access.
/// </summary>
public sealed class CompiledPose
{
    public string Id = string.Empty;
    public float BlendDuration = 0.15f;

    public string[] BoneNames = Array.Empty<string>();
    public BonePoseSample[] Samples = Array.Empty<BonePoseSample>();
    public PoseChannels[] Channels = Array.Empty<PoseChannels>();
    public float[] Weights = Array.Empty<float>();

    /// <summary><see cref="PoseCache.Revision"/> when this pose was compiled.</summary>
    public int Revision;

    public int BoneCount => BoneNames.Length;

    private Dictionary<string, int>? _lookup;

    /// <summary>Index of <paramref name="bone"/> in the arrays (lookup table built on first use).</summary>
    public bool TryFind(string bone, out int index)
    {
        if (_lookup == null)
        {
            var lookup = new Dictionary<string, int>(BoneNames.Length, StringComparer.Ordinal);
            for (int i = 0; i < BoneNames.Length; i++)
                lookup.TryAdd(BoneNames[i], i);
            _lookup = lookup;
        }

        return _lookup.TryGetValue(bone, out index);
    }

    /// <summary>Snapshot of a working-bone dictionary (all channels), e.g. a hit-recovery pose.</summary>
    public static CompiledPose FromSamples(string id, IReadOnlyDictionary<string, BonePoseSample> samples, float blendDuration = 0.15f)
    {
        var pose = new CompiledPose
        {
            Id = id,
            BlendDuration = blendDuration,
            BoneNames = new string[samples.Count],
            Samples = new BonePoseSample[samples.Count],
            Channels = new PoseChannels[samples.Count],
            Weights = new float[samples.Count]
        };

        int i = 0;
        foreach (var (name, sample) in samples)
        {
            pose.BoneNames[i] = name;
            pose.Samples[i] = sample;
            pose.Channels[i] = PoseChannels.All;
            pose.Weights[i] = 1f;
            i++;
        }

        return pose;
    }

    internal static BonePoseSample Identity => new() { Position = Vector3.Zero, Rotation = Quaternion.Identity, Scale = Vector3.One };
}

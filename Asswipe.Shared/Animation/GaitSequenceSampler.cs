using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Samples speed-tiered gait pose sequences (Animation Bootcamp style): a handful of key poses per gait, spaced over
/// the locomotion phase and interpolated with a non-linear curve, two neighbouring speed tiers crossfaded by speed.
///
/// Owns its scratch buffers, so after warm-up a sample allocates nothing. Not thread-safe: one instance per system.
/// </summary>
public sealed class GaitSequenceSampler
{
    private readonly List<CompiledPose> _resolved = new(8);
    private readonly Dictionary<string, BonePoseSample> _tierA = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _tierB = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _sneakA = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _sneakB = new(StringComparer.Ordinal);
    private readonly Quaternion[] _quats = new Quaternion[4];
    private readonly float[] _weights = new float[4];
    private readonly CompiledPose?[] _keys = new CompiledPose?[4];

    /// <summary>
    /// Picks the two tiers bracketing <paramref name="speed"/> and the eased crossfade weight between them.
    /// Below the slowest tier both indices are the slowest; above the fastest, the fastest. Returns false when there are no tiers.
    /// </summary>
    public static bool ResolveTiers(List<GaitTierData>? gaits, float speed, in PoseBlendSettings tierBlend, out int a, out int b, out float weight)
    {
        a = b = -1;
        weight = 0f;
        if (gaits == null || gaits.Count == 0) return false;

        int below = -1, above = -1, slowest = 0, fastest = 0;
        for (int i = 0; i < gaits.Count; i++)
        {
            float s = gaits[i].Speed;
            if (s < gaits[slowest].Speed) slowest = i;
            if (s > gaits[fastest].Speed) fastest = i;
            if (s <= speed && (below < 0 || s > gaits[below].Speed)) below = i;
            if (s > speed && (above < 0 || s < gaits[above].Speed)) above = i;
        }

        if (below < 0) { a = b = slowest; return true; }
        if (above < 0) { a = b = fastest; return true; }

        float span = gaits[above].Speed - gaits[below].Speed;
        float raw = span > 1e-4f ? (speed - gaits[below].Speed) / span : 1f;
        a = below;
        b = above;
        weight = tierBlend.Evaluate(raw);
        return true;
    }

    /// <summary>
    /// Writes <paramref name="basePose"/> with the sequence sampled at <paramref name="phase"/> into <paramref name="output"/>.
    /// Missing pose ids are skipped, so the effective length is the number of poses that resolve. Returns false (output =
    /// base) when none resolve.
    /// </summary>
    public bool SampleSequence(
        PoseCache cache,
        List<ProtoId<PosePrototype>>? poses,
        float phase,
        in PoseBlendSettings blend,
        Dictionary<string, BonePoseSample> basePose,
        Dictionary<string, BonePoseSample> output)
    {
        PoseMath.CopyInto(output, basePose);

        _resolved.Clear();
        if (poses != null)
        {
            foreach (var id in poses)
                if (cache.TryGet(id, out var pose)) _resolved.Add(pose);
        }

        int n = _resolved.Count;
        if (n == 0) return false;

        if (n == 1)
        {
            PoseMath.BlendPoseIntoWorking(output, _resolved[0], 1f);
            return true;
        }

        phase = Wrap01(phase);
        float f = phase * n;
        int i = Math.Min((int)MathF.Floor(f), n - 1);
        float t = f - i;

        if (blend.Curve == PoseBlendCurve.CatmullRom && n >= 3)
        {
            SampleCatmullRom(output, basePose, _resolved[(i - 1 + n) % n], _resolved[i], _resolved[(i + 1) % n], _resolved[(i + 2) % n], t);
            return true;
        }

        // Pairwise: base -> key i at full weight, then towards key i+1 by the eased weight.
        float w = blend.Evaluate(t);
        PoseMath.BlendPoseIntoWorking(output, _resolved[i], 1f);
        PoseMath.BlendPoseIntoWorking(output, _resolved[(i + 1) % n], w);
        return true;
    }

    /// <summary>
    /// Full gait layer: samples tiers <see cref="ProceduralLocomotionComponent.TierA"/>/<see cref="ProceduralLocomotionComponent.TierB"/>
    /// at the current phase, crossfades them by <see cref="ProceduralLocomotionComponent.TierWeight"/> and blends the result
    /// into <paramref name="working"/> by GaitWeight x StrideAmount. Returns false when nothing was applied.
    /// </summary>
    public bool Apply(PoseCache cache, in ProceduralLocomotionComponent loco, Dictionary<string, BonePoseSample> working)
    {
        var gaits = loco.Gaits;
        if (gaits == null || gaits.Count == 0 || loco.TierA < 0 || loco.TierA >= gaits.Count)
            return false;

        float layerWeight = Math.Clamp(loco.GaitWeight, 0f, 1f) * Math.Clamp(loco.StrideAmount, 0f, 1.2f);
        if (layerWeight < 0.0001f) return false;

        if (!SampleTiers(cache, gaits, loco.TierA, loco.TierB, loco.TierWeight, in loco, working, _tierA, _tierB))
            return false;

        // Sneaking: the sneak tiers replace the normal ones by Sneak (both sampled at the same phase).
        float sneak = Math.Clamp(loco.Sneak, 0f, 1f);
        if (sneak > 0.0001f && loco.SneakGaits is { Count: > 0 } sneakGaits &&
            SampleTiers(cache, sneakGaits, loco.SneakTierA, loco.SneakTierB, loco.SneakTierWeight, in loco, working, _sneakA, _sneakB))
            PoseMath.BlendInto(_tierA, _sneakA, sneak);

        PoseMath.BlendInto(working, _tierA, layerWeight);
        return true;
    }

    /// <summary>Samples tiers a and b of <paramref name="gaits"/> at the phase and crossfades them into <paramref name="outA"/>.</summary>
    private bool SampleTiers(PoseCache cache, List<GaitTierData> gaits, int a, int b, float weight, in ProceduralLocomotionComponent loco,
        Dictionary<string, BonePoseSample> working, Dictionary<string, BonePoseSample> outA, Dictionary<string, BonePoseSample> outB)
    {
        if (a < 0 || a >= gaits.Count) return false;
        var tierA = gaits[a];
        bool hasA = SampleSequence(cache, tierA.Poses, loco.CurrentPhase, tierA.OverrideBlend ? tierA.Blend : loco.PoseBlend, working, outA);

        bool useB = b >= 0 && b < gaits.Count && b != a && MathF.Abs(weight) > 0.0001f;
        if (useB)
        {
            var tierB = gaits[b];
            bool hasB = SampleSequence(cache, tierB.Poses, loco.CurrentPhase, tierB.OverrideBlend ? tierB.Blend : loco.PoseBlend, working, outB);
            if (!hasA && !hasB) return false;

            // An empty tier contributes the incoming (rest/base) pose, so crossfading into "IK only" still eases.
            PoseMath.BlendInto(outA, outB, weight);
            return true;
        }
        return hasA;
    }

    private void SampleCatmullRom(
        Dictionary<string, BonePoseSample> output,
        Dictionary<string, BonePoseSample> basePose,
        CompiledPose p0, CompiledPose p1, CompiledPose p2, CompiledPose p3, float t)
    {
        PoseEasing.CatmullRomWeights(t, out _weights[0], out _weights[1], out _weights[2], out _weights[3]);
        _keys[0] = p0; _keys[1] = p1; _keys[2] = p2; _keys[3] = p3;

        // Every bone any of the four keys drives. Bones a key does not drive use the base value for that key.
        for (int k = 0; k < 4; k++)
        {
            var key = _keys[k]!;
            for (int b = 0; b < key.BoneNames.Length; b++)
            {
                string bone = key.BoneNames[b];
                if (!basePose.TryGetValue(bone, out var baseSample)) continue;
                if (IsDrivenByEarlierKey(bone, k)) continue;

                Vector3 pos = Vector3.Zero, scale = Vector3.Zero;
                PoseChannels any = PoseChannels.None;
                for (int j = 0; j < 4; j++)
                {
                    var sample = SampleKey(_keys[j]!, bone, baseSample, out var channels, out float boneWeight);
                    any |= channels;
                    pos += sample.Position * _weights[j];
                    scale += sample.Scale * _weights[j];
                    _quats[j] = sample.Rotation;
                }

                var result = baseSample;
                if ((any & PoseChannels.Position) != 0) result.Position = pos;
                if ((any & PoseChannels.Scale) != 0) result.Scale = scale;
                if ((any & PoseChannels.Rotation) != 0) result.Rotation = PoseMath.WeightedRotation(_quats[1], _quats, _weights);
                output[bone] = result;
            }
        }

        _keys[0] = _keys[1] = _keys[2] = _keys[3] = null;
    }

    private bool IsDrivenByEarlierKey(string bone, int k)
    {
        for (int j = 0; j < k; j++)
            if (_keys[j]!.TryFind(bone, out _)) return true;
        return false;
    }

    /// <summary>Key pose value for a bone, with undriven channels (or bones) falling back to the base value; per-bone weight applied.</summary>
    private static BonePoseSample SampleKey(CompiledPose key, string bone, in BonePoseSample baseSample, out PoseChannels channels, out float weight)
    {
        if (!key.TryFind(bone, out int index))
        {
            channels = PoseChannels.None;
            weight = 0f;
            return baseSample;
        }

        channels = key.Channels[index];
        weight = key.Weights[index];
        return PoseMath.BlendSample(baseSample, key.Samples[index], channels, weight);
    }

    public static float Wrap01(float phase)
    {
        if (!float.IsFinite(phase)) return 0f;
        phase %= 1f;
        return phase < 0f ? phase + 1f : phase;
    }
}

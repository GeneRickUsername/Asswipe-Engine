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
    private readonly List<float> _spans = new(8);
    private readonly Dictionary<string, BonePoseSample> _tierA = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _tierB = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _sneakA = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _sneakB = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _lowA = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _lowB = new(StringComparer.Ordinal);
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
        Dictionary<string, BonePoseSample> output,
        List<float>? durations = null,
        bool reverse = false)
    {
        PoseMath.CopyInto(output, basePose);

        _resolved.Clear();
        _spans.Clear();
        bool timed = durations != null && poses != null && durations.Count == poses.Count;
        if (poses != null)
        {
            for (int k = 0; k < poses.Count; k++)
            {
                if (!cache.TryGet(poses[k], out var pose)) continue;
                _resolved.Add(pose);
                _spans.Add(timed && float.IsFinite(durations![k]) ? MathF.Max(0f, durations[k]) : 1f);
            }
        }

        int n = _resolved.Count;
        if (n == 0) return false;

        if (n == 1)
        {
            PoseMath.BlendPoseIntoWorking(output, _resolved[0], 1f);
            return true;
        }

        phase = Wrap01(reverse ? -phase : phase);
        StepAt(_spans, phase, out int i, out float t);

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
    /// Which step a cycle phase falls in, and how far through it: evenly spaced when every span is equal, otherwise each
    /// step's share of the cycle is its span over the total (per-step durations). Pose i is reached at the start of its slot
    /// and the slot is the travel toward pose i+1, as with the evenly spaced keys.
    /// </summary>
    public static void StepAt(IReadOnlyList<float> spans, float phase, out int index, out float t)
    {
        int n = spans.Count;
        float total = 0f;
        for (int k = 0; k < n; k++) total += spans[k];
        if (n == 0) { index = 0; t = 0f; return; }
        if (total <= 1e-6f)
        {
            float f = phase * n;
            index = Math.Min((int)MathF.Floor(f), n - 1);
            t = f - index;
            return;
        }
        // Durations are the travel INTO each pose, so pose k's slot (travel from k to k+1) is span[k+1].
        float pos = phase * total, acc = 0f;
        for (int k = 0; k < n; k++)
        {
            float span = spans[(k + 1) % n];
            if (pos < acc + span || k == n - 1)
            {
                index = k;
                t = span > 1e-6f ? Math.Clamp((pos - acc) / span, 0f, 1f) : 1f;
                return;
            }
            acc += span;
        }
        index = n - 1; t = 1f;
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

        // Lower stances: the crawl (stance 2) over the sneak, then the prone crawl (stance 3) over the crawl.
        float crawl = Math.Clamp(loco.Crawl, 0f, 1f);
        if (crawl > 0.0001f && loco.CrawlGaits is { Count: > 0 } crawlGaits &&
            SampleTiers(cache, crawlGaits, loco.CrawlTierA, loco.CrawlTierB, loco.CrawlTierWeight, in loco, working, _lowA, _lowB))
            PoseMath.BlendInto(_tierA, _lowA, crawl);
        float prone = Math.Clamp(loco.Prone, 0f, 1f);
        if (prone > 0.0001f && loco.ProneGaits is { Count: > 0 } proneGaits &&
            SampleTiers(cache, proneGaits, loco.ProneTierA, loco.ProneTierB, loco.ProneTierWeight, in loco, working, _lowA, _lowB))
            PoseMath.BlendInto(_tierA, _lowA, prone);

        PoseMath.BlendInto(working, _tierA, layerWeight);
        return true;
    }

    /// <summary>
    /// Samples tiers a and b of <paramref name="gaits"/> at the phase and crossfades them into <paramref name="outA"/>. A
    /// backstep needs no mirrored read of the cycle: the phase itself runs backwards (ProceduralLocomotionSystem), so the
    /// sampled pose, its spline tangents and the foot targets all stay continuous when the direction reverses.
    /// </summary>
    private bool SampleTiers(PoseCache cache, List<GaitTierData> gaits, int a, int b, float weight, in ProceduralLocomotionComponent loco,
        Dictionary<string, BonePoseSample> working, Dictionary<string, BonePoseSample> outA, Dictionary<string, BonePoseSample> outB)
    {
        if (a < 0 || a >= gaits.Count) return false;
        var tierA = gaits[a];
        bool hasA = SampleSequence(cache, tierA.Poses, loco.CurrentPhase, tierA.OverrideBlend ? tierA.Blend : loco.PoseBlend, working, outA, tierA.Durations, false);

        bool useB = b >= 0 && b < gaits.Count && b != a && MathF.Abs(weight) > 0.0001f;
        if (useB)
        {
            var tierB = gaits[b];
            bool hasB = SampleSequence(cache, tierB.Poses, loco.CurrentPhase, tierB.OverrideBlend ? tierB.Blend : loco.PoseBlend, working, outB, tierB.Durations, false);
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

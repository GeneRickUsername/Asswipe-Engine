using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Animation;

/// <summary>Timing and sampling shared by every pose chain (attack steps, maneuver chains, the editor's sequencer).</summary>
public static class PoseChainMath
{
    /// <summary>Sum of every step's duration and hold, plus <paramref name="returnTime"/>.</summary>
    public static float Length(IReadOnlyList<PoseChainStep> steps, float returnTime)
    {
        float t = MathF.Max(0f, returnTime);
        for (int i = 0; i < steps.Count; i++) t += steps[i].Length;
        return t;
    }

    /// <summary>Seconds from the chain's start to the moment step <paramref name="index"/> is reached (its travel done).</summary>
    public static float ReachTime(IReadOnlyList<PoseChainStep> steps, int index)
    {
        float t = 0f;
        for (int i = 0; i <= index && i < steps.Count; i++)
        {
            t += MathF.Max(0f, steps[i].Duration);
            if (i < index) t += MathF.Max(0f, steps[i].Hold);
        }
        return t;
    }

    /// <summary>
    /// Where the chain is at <paramref name="time"/> seconds: blending from step <paramref name="from"/> (-1 = what is
    /// underneath) into step <paramref name="to"/> (-1 = back out, after the last step) at eased weight <paramref name="weight"/>.
    /// <list type="bullet">
    /// <item><paramref name="loop"/>: time wraps over one lap, and the first step's travel starts from the last step.</item>
    /// <item><paramref name="reverse"/>: the timeline is read from its end, so playing 0 -> length shows the chain backwards
    /// (the return runs first, as a blend-in to the last step, and the first step's travel last, as the blend-out).</item>
    /// </list>
    /// </summary>
    public static void Sample(IReadOnlyList<PoseChainStep> steps, float time, float returnTime, bool loop, bool reverse,
        out int from, out int to, out float weight)
    {
        int n = steps.Count;
        if (n == 0) { from = to = -1; weight = 0f; return; }
        float ret = loop ? 0f : MathF.Max(0f, returnTime);
        float total = Length(steps, ret);
        float t = time;
        if (loop && total > 1e-5f) { t %= total; if (t < 0f) t += total; }
        t = Math.Clamp(t, 0f, MathF.Max(0f, total));
        if (reverse) t = total - t;

        for (int i = 0; i < n; i++)
        {
            var step = steps[i];
            float d = MathF.Max(0f, step.Duration);
            if (t < d)
            {
                from = i == 0 ? (loop ? n - 1 : -1) : i - 1;
                to = i;
                weight = Ease(step.Ease, d > 1e-5f ? t / d : 1f);
                return;
            }
            t -= d;
            float h = MathF.Max(0f, step.Hold);
            if (t < h || (i == n - 1 && ret <= 1e-5f))
            {
                from = i == 0 ? (loop ? n - 1 : -1) : i - 1;
                to = i;
                weight = 1f;
                return;
            }
            t -= h;
        }
        from = n - 1; to = -1;
        weight = ret > 1e-5f ? Ease(StepEase.Smooth, Math.Clamp(t / ret, 0f, 1f)) : 1f;
    }

    public static float Ease(StepEase ease, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return ease switch
        {
            StepEase.Linear => t,
            StepEase.In => t * t * t,
            StepEase.Out => 1f - (1f - t) * (1f - t) * (1f - t),
            StepEase.Step => 1f,
            _ => t * t * (3f - 2f * t),
        };
    }

    /// <summary>
    /// Blends a sampled chain position into <paramref name="working"/> at <paramref name="layerWeight"/>: the "from" pose at
    /// full step weight, then the "to" pose over it by the eased weight (blending out = the "from" pose fading by 1 - weight).
    /// Returns the weights actually applied (from, to), for tests and debug readouts.
    /// </summary>
    public static (float From, float To) Apply(PoseLookup cache, IReadOnlyList<PoseChainStep> steps, int from, int to, float weight,
        Dictionary<string, Components.Animation.BonePoseSample> working, float layerWeight = 1f)
    {
        float wFrom = 0f, wTo = 0f;
        if (from >= 0 && from < steps.Count)
        {
            wFrom = layerWeight * Math.Clamp(steps[from].Weight, 0f, 1f) * (to < 0 ? 1f - weight : 1f);
            if (wFrom > 1e-4f && cache.TryGet(steps[from].Pose, out var a)) PoseMath.BlendPoseIntoWorking(working, a, wFrom);
        }
        if (to >= 0 && to < steps.Count)
        {
            wTo = layerWeight * Math.Clamp(steps[to].Weight, 0f, 1f) * weight;
            if (wTo > 1e-4f && cache.TryGet(steps[to].Pose, out var b)) PoseMath.BlendPoseIntoWorking(working, b, wTo);
        }
        return (wFrom, wTo);
    }
}


using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>Timing and sampling of <see cref="AttackDefinition.Steps"/> pose chains.</summary>
public static class AttackChain
{
    /// <summary>Windup, active and recovery seconds of an attack: from its chain when it has one, else its own fields.</summary>
    public static (float Windup, float Active, float Recovery) Timing(AttackDefinition atk)
    {
        if (!atk.HasChain) return (atk.Windup, atk.Active, atk.Recovery);
        StrikeRange(atk, out int first, out int last);
        float scale = 1f / MathF.Max(0.05f, atk.TimeScale);
        float windup = 0f, active = 0f, recovery = MathF.Max(0f, atk.Return);
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            float len = atk.Steps[i].Length;
            if (i < first) windup += len;
            else if (i <= last) active += len;
            else recovery += len;
        }
        return (MathF.Max(1e-3f, windup * scale), MathF.Max(1e-3f, active * scale), MathF.Max(1e-3f, recovery * scale));
    }

    /// <summary>First and last strike steps (the last step when none is marked).</summary>
    public static void StrikeRange(AttackDefinition atk, out int first, out int last)
    {
        first = last = -1;
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            if (!atk.Steps[i].Strike) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) first = last = atk.Steps.Count - 1;
    }

    /// <summary>Seconds into the chain (unscaled, as authored) for an attack in <paramref name="state"/> at <paramref name="stateTime"/>.</summary>
    public static float ChainTime(AttackDefinition atk, CombatActionState state, float stateTime)
    {
        var (w, a, _) = Timing(atk);
        float t = state switch
        {
            CombatActionState.Windup => stateTime,
            CombatActionState.Active => w + stateTime,
            CombatActionState.Recovery => w + a + stateTime,
            _ => 0f,
        };
        return t * MathF.Max(0.05f, atk.TimeScale);
    }

    /// <summary>
    /// Where the chain is at <paramref name="time"/> (authored seconds): blending from step <paramref name="from"/> (-1 =
    /// locomotion) into step <paramref name="to"/> (-1 = back to locomotion, after the last step) at eased weight
    /// <paramref name="weight"/>.
    /// </summary>
    public static void Sample(AttackDefinition atk, float time, out int from, out int to, out float weight) =>
        PoseChainMath.Sample(atk.Steps, time, atk.Return, loop: false, reverse: false, out from, out to, out weight);

    public static float Ease(StepEase ease, float t) => PoseChainMath.Ease(ease, t);
}


using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// The single rule set deciding how a hit is shown, used for players and enemies alike. Pure function of the hit and the
/// target's <see cref="HitReactionComponent"/>, so the server can make the same call later.
/// </summary>
public static class HitReactionRules
{
    public static HitReactionDecision Classify(in HitReactionComponent target, float impulse, HitFlags flags)
    {
        if (target.Dead || (flags & HitFlags.Lethal) != 0)
            return new HitReactionDecision(HitReactionTier.Limp, impulse, 0, 0f);

        float stability = MathF.Max(0.05f, target.Stability);
        float effective = MathF.Max(0f, impulse) / stability;
        if ((flags & HitFlags.Glancing) != 0) effective *= 0.35f;

        if ((flags & (HitFlags.FlinchOnly | HitFlags.Contact)) != 0)
            return new HitReactionDecision(effective > 0.01f ? HitReactionTier.Flinch : HitReactionTier.None, effective, 0, 1f);

        if ((flags & HitFlags.Launch) != 0 || effective >= target.LaunchThreshold)
            return new HitReactionDecision(HitReactionTier.Knockdown, effective, 0, MathF.Min(target.KnockdownMuscle, 0.05f));

        if ((flags & HitFlags.Knockdown) != 0 || effective >= target.KnockdownThreshold)
            return new HitReactionDecision(HitReactionTier.Knockdown, effective, 0, target.KnockdownMuscle);

        return new HitReactionDecision(effective > 0.01f ? HitReactionTier.Flinch : HitReactionTier.None, effective, 0, 1f);
    }

    /// <summary>Downgrades a tier that would exceed the physics budget (Knockdown -> Partial -> Flinch). Limp is kept.</summary>
    public static HitReactionTier Downgrade(HitReactionTier tier) => tier switch
    {
        HitReactionTier.Knockdown => HitReactionTier.Flinch,
        _ => tier
    };
}


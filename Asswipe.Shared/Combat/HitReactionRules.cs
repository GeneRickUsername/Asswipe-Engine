using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

[Flags]
public enum HitFlags : ushort
{
    None = 0,
    /// <summary>The hit kills: the body goes limp.</summary>
    Lethal = 1 << 0,
    /// <summary>Always knock down (sweeps, shield bashes, heavy finishers).</summary>
    Knockdown = 1 << 1,
    /// <summary>Launcher: knockdown with almost no muscle (juggles, explosions).</summary>
    Launch = 1 << 2,
    /// <summary>Hit was blocked by a guard: the impulse went into the shield/weapon arm.</summary>
    Blocked = 1 << 3,
    /// <summary>Glancing/ricochet: only a flinch at most.</summary>
    Glancing = 1 << 4,
    /// <summary>Never escalate past a flinch (scripted, cosmetic).</summary>
    FlinchOnly = 1 << 5,
    /// <summary>Weapon-on-weapon or weapon-on-limb contact in a parry: the limb flinches and takes its damage, but the body is
    /// never stepped, staggered or dropped by it.</summary>
    Contact = 1 << 6
}

/// <summary>What a hit does to the body, cheapest first.</summary>
public enum HitReactionTier : byte
{
    None = 0,
    /// <summary>Procedural spring rotation on the hit bone and a couple of parents. No physics.</summary>
    Flinch = 1,
    /// <summary>Whole-body active ragdoll, then get up.</summary>
    Knockdown = 3,
    /// <summary>Whole-body ragdoll with no muscle (death).</summary>
    Limp = 4
}

public readonly record struct HitReactionDecision(HitReactionTier Tier, float EffectiveImpulse, int ChainDepth, float Muscle);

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

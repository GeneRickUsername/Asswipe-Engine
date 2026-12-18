namespace Asswipe.Shared.Combat;

public enum PainOutcome : byte { None = 0, InPain = 1, Unconscious = 2 }

/// <summary>What a hit's pain check came to: the state, how long it lasts, and the numbers behind it (tests, debug).</summary>
public readonly record struct PainResult(PainOutcome Outcome, float Seconds, float Roll, float Line, bool Penetrated);

/// <summary>
/// The pain rule. A hit hurts only if its damage is over the threshold (Constitution × 0.02). Then a penetrating d20 (d6
/// extras) is rolled, plus one for every point of damage over the threshold. A total over the line (Constitution × 0.01)
/// puts the body in pain for 5 × the difference seconds; if the dice penetrated it is knocked out for 10 × the difference.
/// The threshold and the line come in already changed by whatever modifiers raised the pain events.
/// </summary>
public static class PainRule
{
    public const float ThresholdPerConstitution = 0.02f;
    public const float LinePerConstitution = 0.01f;
    public const float PainSecondsPerPoint = 5f;
    public const float UnconsciousSecondsPerPoint = 10f;

    public static PainResult Resolve(float damage, float threshold, float line, ref SharedRandom random, uint fallbackSeed = 0x2D1CEu)
    {
        if (damage <= threshold) return new PainResult(PainOutcome.None, 0f, 0f, line, false);
        float roll = RollSystem.RollPenetrating(ref random, 20, 6, out bool penetrated, fallbackSeed) + (damage - threshold);
        float difference = roll - line;
        if (difference <= 0f) return new PainResult(PainOutcome.None, 0f, roll, line, penetrated);
        return penetrated
            ? new PainResult(PainOutcome.Unconscious, UnconsciousSecondsPerPoint * difference, roll, line, true)
            : new PainResult(PainOutcome.InPain, PainSecondsPerPoint * difference, roll, line, false);
    }
}

namespace Asswipe.Shared.Combat;

/// <summary>
/// The pain rule. A hit hurts only if its damage is over the threshold (Constitution Ã— 0.02). Then a penetrating d20 (d6
/// extras) is rolled, plus one for every point of damage over the threshold. A total over the line (Constitution Ã— 0.01)
/// puts the body in pain for 5 Ã— the difference seconds; if the dice penetrated it is knocked out for 10 Ã— the difference.
/// The threshold and the line come in already changed by whatever modifiers raised the pain events.
/// </summary>
public static class PainRule
{
    public const float ThresholdPerConstitution = 0.02f;
    public const float LinePerConstitution = 0.01f;
    public const float PainSecondsPerPoint = 5f;
    public const float UnconsciousSecondsPerPoint = 10f;

    public static PainResult Resolve(float damage, float threshold, float line, ref SharedRandom random, uint fallbackSeed = 0x2D1CEu,
        DiceRoll? dice = null)
    {
        if (damage <= threshold) return new PainResult(PainOutcome.None, 0f, 0f, line, false);
        var die = dice ?? new DiceRoll(Die.Pain);
        float roll = die.Roll(ref random, out _, out int natural, fallbackSeed) + (damage - threshold);
        bool penetrated = die.IsCrit(natural);
        float difference = roll - line;
        if (difference <= 0f) return new PainResult(PainOutcome.None, 0f, roll, line, penetrated);
        return penetrated
            ? new PainResult(PainOutcome.Unconscious, UnconsciousSecondsPerPoint * difference, roll, line, true)
            : new PainResult(PainOutcome.InPain, PainSecondsPerPoint * difference, roll, line, false);
    }
}


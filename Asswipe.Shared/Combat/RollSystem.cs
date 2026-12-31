namespace Asswipe.Shared.Combat;

/// <summary>
/// Dice, and nothing else, on top of <see cref="SharedRandom"/> (every machine rolls the same numbers). Other rules
/// (the pain roll, the oxygen roll) decide what a roll means; this only deals the dice.
/// </summary>
public static class RollSystem
{
    /// <summary>A plain die: a whole number from 1 to <paramref name="sides"/>. A random that was never seeded is seeded here
    /// with <paramref name="fallbackSeed"/> so a roll never silently returns the same number forever.</summary>
    public static int Roll(ref SharedRandom random, int sides, uint fallbackSeed = 0x2D1CEu)
    {
        if (random.Seed == 0) random.Seed = fallbackSeed | 1u;
        return 1 + random.Range(Math.Max(1, sides));
    }

    /// <summary>The most extra dice one penetrating roll may add: an escape from an endless run of top faces.</summary>
    public const int MaxPenetrations = 64;

    /// <summary>The die that is rolled for the extra penetration of a die: a d100p uses a d20p's die, a d20p a d6's; any other
    /// die (the d6 included) rolls itself again.</summary>
    public static int ExtraSidesOf(int sides) => sides switch { 100 => 20, 20 => 6, _ => sides };

    /// <summary>
    /// A penetrating roll (a "dXp"). Roll a die of <paramref name="sides"/>; if it shows its top face it penetrates: roll the
    /// die that penetration uses (<see cref="ExtraSidesOf"/>) and add its value minus one, and while that die shows its top
    /// face too, roll the die it uses in turn and add that minus one, so a d100p can run on into a d20 and then d6s. Only one
    /// point is taken off each extra die, however many there are. <paramref name="penetrated"/> is true when the first die
    /// showed its top face (the dice decide that, nothing added afterwards does).
    /// </summary>
    public static int RollPenetrating(ref SharedRandom random, int sides, out bool penetrated, uint fallbackSeed = 0x2D1CEu) =>
        RollPenetrating(ref random, sides, ExtraSidesOf, out penetrated, fallbackSeed);

    /// <summary>A penetrating roll whose extra dice are all <paramref name="extraSides"/> sided (a d20 with d6 penetration).</summary>
    public static int RollPenetrating(ref SharedRandom random, int sides, int extraSides, out bool penetrated, uint fallbackSeed = 0x2D1CEu) =>
        RollPenetrating(ref random, sides, _ => extraSides, out penetrated, fallbackSeed);

    /// <summary>A penetrating roll that also reports the first die (the raw roll a 1 fumble or a 19 near-critical is judged on).</summary>
    public static int RollPenetrating(ref SharedRandom random, int sides, out int firstDie, out bool penetrated, uint fallbackSeed = 0x2D1CEu)
    {
        int total = RollPenetrating(ref random, sides, ExtraSidesOf, out penetrated, out firstDie, fallbackSeed);
        return total;
    }

    /// <summary>A penetrating roll of a <see cref="Die"/>.</summary>
    public static int RollPenetrating(ref SharedRandom random, Die die, out int firstDie, out bool penetrated, uint fallbackSeed = 0x2D1CEu)
    {
        Func<int, int> extraOf = die.ExtraSides > 0 ? _ => die.ExtraSides : ExtraSidesOf;
        return RollPenetrating(ref random, die.Sides, extraOf, out penetrated, out firstDie, fallbackSeed);
    }

    private static int RollPenetrating(ref SharedRandom random, int sides, Func<int, int> extraOf, out bool penetrated, uint fallbackSeed) =>
        RollPenetrating(ref random, sides, extraOf, out penetrated, out _, fallbackSeed);

    private static int RollPenetrating(ref SharedRandom random, int sides, Func<int, int> extraOf, out bool penetrated, out int firstDie, uint fallbackSeed)
    {
        int top = Math.Max(1, sides);
        int total = Roll(ref random, top, fallbackSeed);
        firstDie = total;
        penetrated = total == top;
        int die = top;
        for (int count = 0; penetrated && count < MaxPenetrations; count++)
        {
            die = Math.Max(1, extraOf(die));
            int extra = Roll(ref random, die, fallbackSeed);
            total += extra - 1;
            if (extra != die) break;
        }
        return total;
    }
}

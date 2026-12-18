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

    /// <summary>
    /// A penetrating roll. Roll a die of <paramref name="sides"/>; if it shows its top face it penetrates: roll an extra die
    /// of <paramref name="extraSides"/> and add its value minus one, and while the extra die shows its top face too, add and
    /// roll another. <paramref name="penetrated"/> is true when the first die showed its top face (the dice decide that,
    /// nothing added afterwards does).
    /// </summary>
    public static int RollPenetrating(ref SharedRandom random, int sides, int extraSides, out bool penetrated, uint fallbackSeed = 0x2D1CEu)
    {
        int total = Roll(ref random, sides, fallbackSeed);
        penetrated = total == sides;
        if (!penetrated) return total;
        int extra;
        int guard = 0;
        do
        {
            extra = Roll(ref random, extraSides, fallbackSeed);
            total += extra - 1;
        } while (extra == extraSides && ++guard < 64);
        return total;
    }
}

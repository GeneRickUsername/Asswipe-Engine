namespace Asswipe.Shared.Combat;

/// <summary>
/// What one side rolls: the die, the rule's own modifier (the defense's -6) and the flat bonuses it brought.
/// <paramref name="CritOn"/> is what the dice must show to crit: the top face of the roll's original die, which stays when
/// the die is swapped, so a lesser die only gets there by penetrating (0: this die's own).
/// </summary>
public readonly record struct DiceRoll(Die Die, int Modifier = 0, int Bonus = 0, int CritOn = 0)
{
    private int Top => CritOn > 0 ? CritOn : Die.Sides;

    /// <summary><paramref name="natural"/> is the dice alone, extra dice included, before modifiers.</summary>
    public bool IsCrit(int natural) => natural >= Top;
    public bool IsNearCrit(int natural) => natural == Top - 1;

    /// <summary>Rolls the die (penetrating) and adds the modifier and the bonus.</summary>
    public int Roll(ref SharedRandom random, out int firstDie, out int natural, uint fallbackSeed = 0x2D1CEu)
    {
        natural = RollSystem.RollPenetrating(ref random, Die, out firstDie, out _, fallbackSeed);
        return natural + Modifier + Bonus;
    }

    public int Roll(ref SharedRandom random, uint fallbackSeed = 0x2D1CEu) => Roll(ref random, out _, out _, fallbackSeed);
}

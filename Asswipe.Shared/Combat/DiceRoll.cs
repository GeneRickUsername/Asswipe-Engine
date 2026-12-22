namespace Asswipe.Shared.Combat;

/// <summary>What one side rolls: the die, the rule's own modifier (the defense's -6) and the flat bonuses it brought.</summary>
public readonly record struct DiceRoll(Die Die, int Modifier = 0, int Bonus = 0)
{
    /// <summary>Rolls the die (penetrating) and adds the modifier and the bonus.</summary>
    public int Roll(ref SharedRandom random, out int firstDie, out bool penetrated, uint fallbackSeed = 0x2D1CEu) =>
        RollSystem.RollPenetrating(ref random, Die, out firstDie, out penetrated, fallbackSeed) + Modifier + Bonus;

    public int Roll(ref SharedRandom random, uint fallbackSeed = 0x2D1CEu) => Roll(ref random, out _, out _, fallbackSeed);
}

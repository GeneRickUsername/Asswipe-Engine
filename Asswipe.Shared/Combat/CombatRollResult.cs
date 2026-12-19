namespace Asswipe.Shared.Combat;

/// <summary>The result of <see cref="CombatRoll.Resolve"/>.</summary>
public readonly record struct CombatRollResult(
    RollOutcome Outcome, int AttackRoll, int DefenseRoll, int AttackFirstDie, int DefenseFirstDie,
    float AttackSpeed, float DefenseSpeed, int FumbleScore)
{
    /// <summary>The blow lands.</summary>
    public bool Lands => Outcome is RollOutcome.Hit or RollOutcome.CriticalHit or RollOutcome.DefenderFumble;
}


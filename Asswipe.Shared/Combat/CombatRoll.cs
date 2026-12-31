namespace Asswipe.Shared.Combat;

/// <summary>
/// The attack and defense roll-off, from the Rolls and skills design. The attacker rolls a d20p and the defender a d20p
/// minus <see cref="DefenseHandicap"/> (how hard it is to defend a blow), each plus their bonuses. The defender wins ties.
/// A crit is the dice reaching the top face of the roll's original die (20 for a d20p), before modifiers, when the other
/// side's dice did not; one under it is a near critical. A lesser die swapped in gets there only by penetrating. A first die
/// of 1 is a fumble, with the exceptions in <see cref="RollOutcome"/>. The dice and the -6 are only defaults:
/// <see cref="RollRules"/> lets events change them.
/// </summary>
public static class CombatRoll
{
    public const int DefenseHandicap = 6;
    public const float NearCriticalAttackSpeed = 1.2f, NearCriticalDefenseSpeed = 1.5f, CriticalSpeed = 2f;
    /// <summary>The fumble score is the margin times this, plus a d1000p.</summary>
    public const int FumbleMarginScale = 10;
    public const int FumbleDieSides = 1000;

    /// <summary>The roll-off with the default dice.</summary>
    public static CombatRollResult Resolve(ref SharedRandom random, int attackBonus = 0, int defenseBonus = 0) =>
        Resolve(ref random, new DiceRoll(Die.D20, Bonus: attackBonus), new DiceRoll(Die.D20, -DefenseHandicap, defenseBonus));

    /// <summary>The roll-off with what each side rolls (<see cref="RollRules.For"/>), fumble dice included.</summary>
    public static CombatRollResult Resolve(ref SharedRandom random, DiceRoll attackRoll, DiceRoll defenseRoll,
        DiceRoll? attackerFumble = null, DiceRoll? defenderFumble = null)
    {
        int attack = attackRoll.Roll(ref random, out int attackFirst, out int attackNatural);
        int defense = defenseRoll.Roll(ref random, out int defenseFirst, out int defenseNatural);
        bool attackCrit = attackRoll.IsCrit(attackNatural), defenseCrit = defenseRoll.IsCrit(defenseNatural);
        bool attackLands = attack > defense; // ties go to the defender

        float attackSpeed = attackRoll.IsNearCrit(attackNatural) ? NearCriticalAttackSpeed : 1f;
        float defenseSpeed = defenseRoll.IsNearCrit(defenseNatural) ? NearCriticalDefenseSpeed : 1f;
        bool attackFumbled = attackFirst == 1, defenseFumbled = defenseFirst == 1;

        RollOutcome outcome;
        int fumbleScore = 0;
        if (attackFumbled && defenseFumbled) outcome = RollOutcome.BothFumble;
        else if (attackFumbled)
        {
            if (attackLands) outcome = RollOutcome.AttackMissed;
            else
            {
                outcome = RollOutcome.AttackerFumble;
                fumbleScore = (defense - attack) * FumbleMarginScale + (attackerFumble ?? new DiceRoll(new Die(FumbleDieSides))).Roll(ref random);
            }
        }
        else if (defenseFumbled)
        {
            if (!attackLands) outcome = RollOutcome.Defended; // a 1 that still holds is a plain block
            else
            {
                outcome = RollOutcome.DefenderFumble;
                fumbleScore = (attack - defense) * FumbleMarginScale + (defenderFumble ?? new DiceRoll(new Die(FumbleDieSides))).Roll(ref random);
            }
        }
        else if (attackLands)
        {
            bool crit = attackCrit && !defenseCrit;
            outcome = crit ? RollOutcome.CriticalHit : RollOutcome.Hit;
            if (crit) attackSpeed = CriticalSpeed;
        }
        else
        {
            bool crit = defenseCrit && !attackCrit;
            outcome = crit ? RollOutcome.CriticalDefense : RollOutcome.Defended;
            if (crit) defenseSpeed = CriticalSpeed;
        }
        return new CombatRollResult(outcome, attack, defense, attackFirst, defenseFirst, attackSpeed, defenseSpeed, fumbleScore);
    }
}


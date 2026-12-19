namespace Asswipe.Shared.Combat;

/// <summary>
/// The attack and defense roll-off, from the Rolls and skills design. The attacker rolls a d20p and the defender a d20p
/// minus <see cref="DefenseHandicap"/> (how hard it is to defend a blow), each plus their bonuses. The defender wins ties.
/// Penetration is a crit, but only when the other side did not penetrate too. A first die of 19 is a near critical (judged
/// on the first raw roll). A first die of 1 is a fumble, with the exceptions in <see cref="RollOutcome"/>.
/// </summary>
public static class CombatRoll
{
    public const int DefenseHandicap = 6;
    public const float NearCriticalAttackSpeed = 1.2f, NearCriticalDefenseSpeed = 1.5f, CriticalSpeed = 2f;
    /// <summary>The fumble score is the margin times this, plus a d1000p.</summary>
    public const int FumbleMarginScale = 10;
    public const int FumbleDieSides = 1000;

    public static CombatRollResult Resolve(ref SharedRandom random, int attackBonus = 0, int defenseBonus = 0)
    {
        int attack = RollSystem.RollPenetrating(ref random, 20, out int attackFirst, out bool attackPenetrated) + attackBonus;
        int defense = RollSystem.RollPenetrating(ref random, 20, out int defenseFirst, out bool defensePenetrated) - DefenseHandicap + defenseBonus;
        bool attackLands = attack > defense; // ties go to the defender

        float attackSpeed = attackFirst == 19 ? NearCriticalAttackSpeed : 1f;
        float defenseSpeed = defenseFirst == 19 ? NearCriticalDefenseSpeed : 1f;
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
                fumbleScore = (defense - attack) * FumbleMarginScale + RollSystem.RollPenetrating(ref random, FumbleDieSides, out _);
            }
        }
        else if (defenseFumbled)
        {
            if (!attackLands) outcome = RollOutcome.Defended; // a 1 that still holds is a plain block
            else
            {
                outcome = RollOutcome.DefenderFumble;
                fumbleScore = (attack - defense) * FumbleMarginScale + RollSystem.RollPenetrating(ref random, FumbleDieSides, out _);
            }
        }
        else if (attackLands)
        {
            bool crit = attackPenetrated && !defensePenetrated;
            outcome = crit ? RollOutcome.CriticalHit : RollOutcome.Hit;
            if (crit) attackSpeed = CriticalSpeed;
        }
        else
        {
            bool crit = defensePenetrated && !attackPenetrated;
            outcome = crit ? RollOutcome.CriticalDefense : RollOutcome.Defended;
            if (crit) defenseSpeed = CriticalSpeed;
        }
        return new CombatRollResult(outcome, attack, defense, attackFirst, defenseFirst, attackSpeed, defenseSpeed, fumbleScore);
    }
}


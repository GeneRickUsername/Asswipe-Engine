namespace Asswipe.Shared.Combat;

/// <summary>Skills and checks from the Rolls and skills design.</summary>
public static class SkillRules
{
    public const int MaxMastery = 100;
    public const int AbilityFloor = 101, AbilityCeiling = 2201;

    public static SkillLevel LevelOf(int mastery) => mastery switch
    {
        <= 0 => SkillLevel.Unskilled,
        <= 25 => SkillLevel.Novice,
        <= 50 => SkillLevel.Average,
        <= 75 => SkillLevel.Advanced,
        <= 87 => SkillLevel.Expert,
        _ => SkillLevel.Master,
    };

    /// <summary>The die rolled to improve a skill at this mastery: d12p (unskilled and novice), d8p, d6p, d4p, d3p (master).</summary>
    public static int ImproveSides(int mastery) => LevelOf(mastery) switch
    {
        SkillLevel.Unskilled or SkillLevel.Novice => 12,
        SkillLevel.Average => 8,
        SkillLevel.Advanced => 6,
        SkillLevel.Expert => 4,
        _ => 3,
    };

    /// <summary>The integer modifier an ability score gives a skill: linear from -5 (at 101) to 5 (at 2201).</summary>
    public static int AbilityModifier(int score)
    {
        float t = (Math.Clamp(score, AbilityFloor, AbilityCeiling) - AbilityFloor) / (float)(AbilityCeiling - AbilityFloor);
        return (int)MathF.Round(-5f + 10f * t);
    }

    /// <summary>A universal skill's target: the worst relevant ability times 0.01 (1 to 22), so low scores are penalized.</summary>
    public static int UniversalTarget(int worstAbility) =>
        Math.Max(1, (int)MathF.Round(Math.Clamp(worstAbility, AbilityFloor, AbilityCeiling) * 0.01f));

    /// <summary>
    /// A skill check: a d100p (which penetrates into a d20p, then d6s) moved by the task's difficulty. It succeeds by coming
    /// in under <paramref name="target"/>, the skill's mastery plus the ability modifier, or a universal skill's target.
    /// </summary>
    public static bool Check(ref SharedRandom random, int target, TaskDifficulty difficulty, out int roll) =>
        Check(ref random, target, new DiceRoll(Die.D100, (int)difficulty), out roll);

    /// <summary>A skill check with what the fighter rolls (<see cref="RollRules.For"/>).</summary>
    public static bool Check(ref SharedRandom random, int target, DiceRoll dice, out int roll)
    {
        roll = dice.Roll(ref random);
        return roll < target;
    }

    /// <summary>An opposed check: both sides roll a d100p and add their skill mastery. A tie goes to the side that is not acting.</summary>
    public static bool Opposed(ref SharedRandom random, int actorMastery, int resistMastery, out int actorTotal, out int resistTotal) =>
        Opposed(ref random, new DiceRoll(Die.D100, Bonus: actorMastery), new DiceRoll(Die.D100, Bonus: resistMastery),
            out actorTotal, out resistTotal);

    /// <summary>An opposed check with what each side rolls (<see cref="RollRules.For"/>).</summary>
    public static bool Opposed(ref SharedRandom random, DiceRoll actor, DiceRoll resist, out int actorTotal, out int resistTotal)
    {
        actorTotal = actor.Roll(ref random);
        resistTotal = resist.Roll(ref random);
        return actorTotal > resistTotal;
    }

    /// <summary>
    /// Spends experience on a skill: once <paramref name="experience"/> reaches <paramref name="gap"/>, the improvement die
    /// is rolled and added to <paramref name="mastery"/> (to 100), and the same amount comes off the experience, so the
    /// surplus is not lost. Returns the amount gained (0 when the gap was not reached).
    /// </summary>
    public static int TryImprove(ref SharedRandom random, ref int mastery, ref int experience, int gap, DiceRoll? dice = null)
    {
        if (mastery >= MaxMastery || gap <= 0 || experience < gap) return 0;
        int gain = (dice ?? new DiceRoll(new Die(ImproveSides(mastery)))).Roll(ref random);
        gain = Math.Clamp(gain, 0, MaxMastery - mastery);
        mastery += gain;
        experience = Math.Max(0, experience - gain);
        return gain;
    }

    /// <summary>What using a skill teaches, whether it worked or not: 1 for a trivial task, 10 for a difficult one.</summary>
    public static int Experience(int difficulty) => Math.Max(1, (100 + difficulty) / 10);

    /// <summary>A move's timer after a speed specialization: 0.10 s off per point, but never below the connection's minimum.</summary>
    public static float ShavedTime(float time, int speedPoints, float minimumTime) =>
        MathF.Max(MathF.Min(time, minimumTime), time - 0.10f * Math.Max(0, speedPoints));
}


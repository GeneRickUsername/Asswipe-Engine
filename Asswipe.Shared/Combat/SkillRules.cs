namespace Asswipe.Shared.Combat;

/// <summary>The named steps of skill mastery (0 to 100).</summary>
public enum SkillLevel : byte { Unskilled, Novice, Average, Advanced, Expert, Master }

/// <summary>How hard a task is: the modifier moves the roll (a trivial task is rolled at -90).</summary>
public enum TaskDifficulty : sbyte { Trivial = -90, Easy = -80, Average = -40, Difficult = 0, VeryDifficult = 10 }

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
    public static bool Check(ref SharedRandom random, int target, TaskDifficulty difficulty, out int roll)
    {
        roll = RollSystem.RollPenetrating(ref random, 100, out _) + (int)difficulty;
        return roll < target;
    }

    /// <summary>An opposed check: both sides roll a d100p and add their skill mastery. A tie goes to the side that is not acting.</summary>
    public static bool Opposed(ref SharedRandom random, int actorMastery, int resistMastery, out int actorTotal, out int resistTotal)
    {
        actorTotal = RollSystem.RollPenetrating(ref random, 100, out _) + actorMastery;
        resistTotal = RollSystem.RollPenetrating(ref random, 100, out _) + resistMastery;
        return actorTotal > resistTotal;
    }

    /// <summary>
    /// Spends experience on a skill: once <paramref name="experience"/> reaches <paramref name="gap"/>, the improvement die
    /// is rolled and added to <paramref name="mastery"/> (to 100), and the same amount comes off the experience, so the
    /// surplus is not lost. Returns the amount gained (0 when the gap was not reached).
    /// </summary>
    public static int TryImprove(ref SharedRandom random, ref int mastery, ref int experience, int gap)
    {
        if (mastery >= MaxMastery || gap <= 0 || experience < gap) return 0;
        int gain = RollSystem.RollPenetrating(ref random, ImproveSides(mastery), out _);
        gain = Math.Min(gain, MaxMastery - mastery);
        mastery += gain;
        experience = Math.Max(0, experience - gain);
        return gain;
    }

    /// <summary>A move's timer after a speed specialization: 0.10 s off per point, but never below the connection's minimum.</summary>
    public static float ShavedTime(float time, int speedPoints, float minimumTime) =>
        MathF.Max(MathF.Min(time, minimumTime), time - 0.10f * Math.Max(0, speedPoints));
}

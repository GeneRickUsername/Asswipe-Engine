using Asswipe.Shared.Combat;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Prototypes.Building;

namespace Asswipe.Shared.Data.Building;

/// <summary>How well one step was done. Null: it went so wrong that its material is scrap.</summary>
public static class Workmanship
{
    /// <param name="chance">Everything on the builder's side: mastery, ability, specialization, tool and the step's difficulty.</param>
    /// <param name="roll">A d100 that can run past 100. Low is good.</param>
    public static int? Of(int chance, int roll, int mastery, WorkmanshipPrototype rules)
    {
        int difference = chance - roll;
        if (difference <= rules.ScrapAt) return null;
        if (difference <= rules.ShoddyAt) return -2;
        if (difference <= rules.InferiorAt) return -1;
        int made = difference >= rules.MasterworkFrom ? 2 : difference >= rules.SuperiorFrom ? 1 : 0;
        return Math.Min(made, Best(mastery));
    }

    /// <summary>The best someone can make, whatever they roll.</summary>
    public static int Best(int mastery) => SkillRules.LevelOf(mastery) switch
    {
        SkillLevel.Master => ItemQuality.Best,
        SkillLevel.Expert => ItemQuality.Best - 1,
        _ => 0,
    };

    /// <summary>What a finished step teaches: more for harder ones, nothing when it is far below the builder.</summary>
    public static int Experience(int mastery, int difficulty, WorkmanshipPrototype rules) =>
        mastery + difficulty >= rules.TeachesBelow ? 0 : Math.Max(1, (100 - difficulty) / Math.Max(1, rules.DifficultyPerExperience));

    /// <summary>Specialization points a builder has earned: one for each level from average up.</summary>
    public static int PointsEarned(int mastery) => Math.Max(0, (int)SkillRules.LevelOf(mastery) - (int)SkillLevel.Novice);
}

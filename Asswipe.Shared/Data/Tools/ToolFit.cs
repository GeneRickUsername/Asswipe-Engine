using Asswipe.Shared.Prototypes.Tools;

namespace Asswipe.Shared.Data.Tools;

/// <summary>How well a tool suits a step.</summary>
/// <param name="Able">Whether it can do it at all.</param>
/// <param name="Bonus">What it adds to the roll, below 0 for a poor tool.</param>
/// <param name="Lacks">What it falls short in the most, if in anything.</param>
public readonly record struct ToolFit(bool Able, int Bonus, ToolRating? Lacks)
{
    /// <summary>Compares ratings with what a step needs. A rating it doesn't have counts as 0.</summary>
    public static ToolFit Of(IReadOnlyDictionary<ToolRating, int> ratings, IReadOnlyDictionary<ToolRating, int> needs, ToolRulesPrototype rules, int quality = 0)
    {
        int bonus = 0, worst = 0;
        bool able = true;
        ToolRating? lacks = null;
        foreach (var (rating, need) in needs)
        {
            int has = ratings.GetValueOrDefault(rating), over = has - need;
            bonus += over * rules.PerPoint;
            // Something it can't do at all doesn't become possible because little is asked of it.
            if (need > 0 && (has <= 0 || -over > rules.MostUnder)) able = false;
            if (over < worst) (worst, lacks) = (over, rating);
        }
        return new ToolFit(able, Math.Min(bonus, rules.MostExtra) + quality * rules.PerQuality, lacks);
    }

    /// <summary>Seconds that work of <paramref name="seconds"/> takes with it.</summary>
    public float Seconds(float seconds, ToolRulesPrototype rules) => seconds * MathF.Max(rules.Fastest, 1f - Bonus * rules.FasterPerBonus);
}

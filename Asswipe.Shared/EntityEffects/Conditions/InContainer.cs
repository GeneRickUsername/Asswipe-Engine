namespace Asswipe.Shared.EntityEffects.Conditions;

/// <summary>The fluid is in one of these containers (<c>Bloodstream</c>, <c>Stomach</c>, ...).</summary>
public sealed class InContainer : EntityEffectCondition
{
    public List<string> Ids { get; set; } = new();

    protected override bool Test(in EntityEffectArgs args)
    {
        if (args.Container == null) return false;
        foreach (var id in Ids)
            if (string.Equals(id, args.Container.Id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}


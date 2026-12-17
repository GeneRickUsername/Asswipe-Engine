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

/// <summary>There is at least <see cref="Min"/> litres (and, if set, at most <see cref="Max"/>) of the fluid.</summary>
public sealed class FluidAmount : EntityEffectCondition
{
    public float Min { get; set; }
    public float Max { get; set; } = float.PositiveInfinity;

    protected override bool Test(in EntityEffectArgs args)
    {
        float have = args.Available;
        return have >= Min && have <= Max;
    }
}

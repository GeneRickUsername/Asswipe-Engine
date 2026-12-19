namespace Asswipe.Shared.EntityEffects.Conditions;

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


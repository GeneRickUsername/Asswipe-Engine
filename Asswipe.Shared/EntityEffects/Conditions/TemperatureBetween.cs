namespace Asswipe.Shared.EntityEffects.Conditions;

/// <summary>Where it happens is this warm (degrees Celsius).</summary>
public sealed class TemperatureBetween : EntityEffectCondition
{
    public float Min { get; set; } = float.NegativeInfinity;
    public float Max { get; set; } = float.PositiveInfinity;

    protected override bool Test(in EntityEffectArgs args) => args.Temperature >= Min && args.Temperature <= Max;
}

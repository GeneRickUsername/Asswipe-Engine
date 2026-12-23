namespace Asswipe.Shared.EntityEffects.Conditions;

/// <summary>Where it happens has this pressure (kPa).</summary>
public sealed class PressureBetween : EntityEffectCondition
{
    public float Min { get; set; }
    public float Max { get; set; } = float.PositiveInfinity;

    protected override bool Test(in EntityEffectArgs args) => args.Pressure >= Min && args.Pressure <= Max;
}

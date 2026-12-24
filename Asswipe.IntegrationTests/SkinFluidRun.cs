namespace Asswipe.IntegrationTests;

/// <summary>Runs the scenario of fluids between bodies once for all its tests.</summary>
public sealed class SkinFluidRun
{
    public readonly ScenarioRun Run = new("skin-fluids", ScenarioRun.Timeout(4));
}

namespace Asswipe.IntegrationTests;

/// <summary>Runs the chip scenario once for its tests.</summary>
public sealed class ChipRun
{
    public readonly ScenarioRun Run = new("chips", ScenarioRun.Timeout(6));
}

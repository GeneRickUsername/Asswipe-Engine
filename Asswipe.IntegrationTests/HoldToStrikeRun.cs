namespace Asswipe.IntegrationTests;

/// <summary>Runs the hold to strike scenario once for all its tests.</summary>
public sealed class HoldToStrikeRun
{
    public readonly ScenarioRun Run = new("hold-to-strike", ScenarioRun.Timeout(6));
}

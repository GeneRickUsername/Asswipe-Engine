namespace Asswipe.IntegrationTests;

/// <summary>Runs the map restart scenario once for all the map restart tests.</summary>
public sealed class MapRestartRun
{
    public readonly ScenarioRun Run = new("map-restart", ScenarioRun.Timeout(6));
}

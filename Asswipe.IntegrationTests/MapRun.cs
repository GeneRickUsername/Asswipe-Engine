namespace Asswipe.IntegrationTests;

/// <summary>Runs the maps scenario once for all the map game tests.</summary>
public sealed class MapRun
{
    public readonly ScenarioRun Run = new("maps", ScenarioRun.Timeout(8));
}

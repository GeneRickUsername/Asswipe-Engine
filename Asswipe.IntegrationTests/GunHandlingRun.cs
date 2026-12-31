namespace Asswipe.IntegrationTests;

/// <summary>Runs the gun handling scenario once for all its tests.</summary>
public sealed class GunHandlingRun
{
    public readonly ScenarioRun Run = new("gun-handling", ScenarioRun.Timeout(12));
}

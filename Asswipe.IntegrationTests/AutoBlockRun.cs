namespace Asswipe.IntegrationTests;

/// <summary>Runs the automatic block scenario once for all its tests.</summary>
public sealed class AutoBlockRun
{
    public readonly ScenarioRun Run = new("auto-block", ScenarioRun.Timeout(6));
}

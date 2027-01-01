namespace Asswipe.IntegrationTests;

/// <summary>Runs the Factory Floor scenario once for all its tests.</summary>
public sealed class FactoryFloorRun
{
    public readonly ScenarioRun Run = new("factory-floor", ScenarioRun.Timeout(6));
}

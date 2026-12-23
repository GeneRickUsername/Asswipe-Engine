namespace Asswipe.IntegrationTests;

/// <summary>Runs the breathing scenario once for its tests.</summary>
public sealed class BreathRun
{
    public readonly ScenarioRun Run = new("breath", ScenarioRun.Timeout(8));
}

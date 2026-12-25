namespace Asswipe.IntegrationTests;

/// <summary>Runs the close look scenario once for its tests.</summary>
public sealed class CloseLookRun
{
    public readonly ScenarioRun Run = new("close-look", ScenarioRun.Timeout(4));
}

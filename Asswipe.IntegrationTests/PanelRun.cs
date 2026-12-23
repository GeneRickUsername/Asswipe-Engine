namespace Asswipe.IntegrationTests;

/// <summary>Runs the character panel scenario once for its tests.</summary>
public sealed class PanelRun
{
    public readonly ScenarioRun Run = new("panel", ScenarioRun.Timeout(4));
}

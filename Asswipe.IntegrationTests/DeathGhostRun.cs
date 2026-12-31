namespace Asswipe.IntegrationTests;

/// <summary>Runs the death-to-ghost scenario once for its tests.</summary>
public sealed class DeathGhostRun
{
    public readonly ScenarioRun Run = new("death-ghost", ScenarioRun.Timeout(5));
}

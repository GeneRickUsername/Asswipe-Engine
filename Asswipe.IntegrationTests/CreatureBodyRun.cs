namespace Asswipe.IntegrationTests;

/// <summary>Runs the joined creature's scenario once for all its tests.</summary>
public sealed class CreatureBodyRun
{
    public readonly ScenarioRun Run = new("creature-body", ScenarioRun.Timeout(6));
}

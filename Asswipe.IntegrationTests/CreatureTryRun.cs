namespace Asswipe.IntegrationTests;

/// <summary>Runs the scenario of trying a creature out once for all its tests.</summary>
public sealed class CreatureTryRun
{
    public readonly ScenarioRun Run = new("creature-try", ScenarioRun.Timeout(4));
}

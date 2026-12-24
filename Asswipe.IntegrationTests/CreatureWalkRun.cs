namespace Asswipe.IntegrationTests;

/// <summary>Runs the walking creature's scenario once for all its tests.</summary>
public sealed class CreatureWalkRun
{
    public readonly ScenarioRun Run = new("creature-walk", ScenarioRun.Timeout(4));
}

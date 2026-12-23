namespace Asswipe.IntegrationTests;

/// <summary>One run of the spaces scenario, shared by the tests of the class.</summary>
public sealed class SpaceRun
{
    public readonly ScenarioRun Run = new("spaces", ScenarioRun.Timeout(8));
}

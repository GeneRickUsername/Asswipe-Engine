namespace Asswipe.IntegrationTests;

/// <summary>One run of the sky scenario, shared by the tests of the class.</summary>
public sealed class SkyRun
{
    public readonly ScenarioRun Run = new("sky", ScenarioRun.Timeout(8));
}

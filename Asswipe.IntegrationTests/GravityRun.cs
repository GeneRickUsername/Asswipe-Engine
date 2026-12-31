namespace Asswipe.IntegrationTests;

/// <summary>One run of the gravity scenario, shared by the tests of the class.</summary>
public sealed class GravityRun
{
    public readonly ScenarioRun Run = new("gravity", ScenarioRun.Timeout(8));
}

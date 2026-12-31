namespace Asswipe.IntegrationTests;

/// <summary>Runs the scenario of guns up to the eyes once for its tests.</summary>
public sealed class GunCloseLookRun
{
    public readonly ScenarioRun Run = new("gun-close-look", ScenarioRun.Timeout(8));
}

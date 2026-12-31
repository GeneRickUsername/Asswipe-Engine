namespace Asswipe.IntegrationTests;

/// <summary>Runs the trait command scenario once for its tests.</summary>
public sealed class TraitCommandRun
{
    public readonly ScenarioRun Run = new("trait-commands", ScenarioRun.Timeout(5));
}

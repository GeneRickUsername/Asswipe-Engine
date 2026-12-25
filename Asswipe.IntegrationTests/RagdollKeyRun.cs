namespace Asswipe.IntegrationTests;

/// <summary>Runs the ragdoll key scenario once for all its tests.</summary>
public sealed class RagdollKeyRun
{
    public readonly ScenarioRun Run = new("ragdoll-key", ScenarioRun.Timeout(8));
}

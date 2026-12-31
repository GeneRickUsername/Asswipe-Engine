namespace Asswipe.IntegrationTests;

/// <summary>Runs the ragdoll bounce scenario once for all its tests.</summary>
public sealed class RagdollBounceRun
{
    public readonly ScenarioRun Run = new("ragdoll-bounce", ScenarioRun.Timeout(8));
}

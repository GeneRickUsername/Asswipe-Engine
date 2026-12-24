namespace Asswipe.IntegrationTests;

/// <summary>Runs the close quarters scenario once for all the recovery, bind and grapple tests.</summary>
public sealed class CloseQuartersRun
{
    public readonly ScenarioRun Run = new("close-quarters", ScenarioRun.Timeout(6));
}

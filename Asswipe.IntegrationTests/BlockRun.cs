namespace Asswipe.IntegrationTests;

/// <summary>Runs the block station scenario once for its tests.</summary>
public sealed class BlockRun
{
    public readonly ScenarioRun Run = new("blocks", ScenarioRun.Timeout(8));
}

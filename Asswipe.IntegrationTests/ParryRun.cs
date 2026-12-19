using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the parry scenario once for all the block and parry tests.</summary>
public sealed class ParryRun
{
    public readonly ScenarioRun Run = new("parry", ScenarioRun.Timeout(10));
}


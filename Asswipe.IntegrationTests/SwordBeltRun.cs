using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the sword belt scenario once for all the sword belt tests.</summary>
public sealed class SwordBeltRun
{
    public readonly ScenarioRun Run = new("sword-belt", ScenarioRun.Timeout(6));
}


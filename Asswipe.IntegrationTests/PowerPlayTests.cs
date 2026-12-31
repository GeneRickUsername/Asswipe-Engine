using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>A heat generator and power cables in the running game.</summary>
public sealed class PowerPlayTests(PowerRun fixture) : IClassFixture<PowerRun>
{
    [Fact] public void AGeneratorPowersAConsole() { fixture.Run.Assert("load"); fixture.Run.Assert("dark"); fixture.Run.Assert("power"); }

    [Fact] public void ConsolesShareWhatThereIs() => fixture.Run.Assert("shared");

    [Fact] public void ABrokenGeneratorGivesNothing() => fixture.Run.Assert("broken");
}

public sealed class PowerRun
{
    public readonly ScenarioRun Run = new("power", ScenarioRun.Timeout(4));
}

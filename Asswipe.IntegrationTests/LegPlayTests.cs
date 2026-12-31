using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Losing legs in the running game.</summary>
public sealed class LegPlayTests(LegRun fixture) : IClassFixture<LegRun>
{
    [Fact] public void ALegComesOff() { fixture.Run.Assert("load"); fixture.Run.Assert("one.off"); }

    [Fact] public void OneLegHopsAndStaysUp() { fixture.Run.Assert("one.stands"); fixture.Run.Assert("one.hops"); fixture.Run.Assert("one.pushed"); }

    [Fact] public void ACrutchHelps() => fixture.Run.Assert("one.crutch");

    [Fact] public void NoLegsCrawl() { fixture.Run.Assert("none.lies"); fixture.Run.Assert("none.crawls"); }

    [Fact] public void MachineLegsStand() => fixture.Run.Assert("machine");
}

public sealed class LegRun
{
    public readonly ScenarioRun Run = new("legs", ScenarioRun.Timeout(4));
}

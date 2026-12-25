using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the scenario of leaving a map while seated once for its tests.</summary>
public sealed class LeaveSeatedRun
{
    public readonly ScenarioRun Run = new("leave-seated", ScenarioRun.Timeout(5));
}

/// <summary>Nothing of a map stays at the main menu when it is left from a chair.</summary>
public sealed class LeaveSeatedTests(LeaveSeatedRun fixture) : IClassFixture<LeaveSeatedRun>
{
    [Fact] public void AChairOfTheMapGoes() { fixture.Run.Assert("chair.sit"); fixture.Run.Assert("chair.leave"); }
    [Fact] public void ABuggyGoesWithAllItsParts() { fixture.Run.Assert("buggy.sit"); fixture.Run.Assert("buggy.car"); fixture.Run.Assert("buggy.leave"); }
}

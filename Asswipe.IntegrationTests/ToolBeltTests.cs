using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the toolbelt scenario once for all the toolbelt tests.</summary>
public sealed class ToolBeltRun
{
    public readonly ScenarioRun Run = new("tool-belt", ScenarioRun.Timeout(6));
}

/// <summary>Clicking a belt, what is on it, and its loops, and showing what is on a belt nobody wears.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class ToolBeltTests(ToolBeltRun fixture) : IClassFixture<ToolBeltRun>
{
    [Fact] public void ClickOnTheBandTakesTheBeltOffFull() => fixture.Run.Assert("belt.band");
    [Fact] public void ABeltInHandStillShowsItsSword() => fixture.Run.Assert("belt.carried");
    [Fact] public void ToolbeltComesWithItsTools() => fixture.Run.Assert("toolbelt.filled");
    [Fact] public void ToolsLieRoundABeltOnTheFloor() => fixture.Run.Assert("toolbelt.floor");
    [Fact] public void ToolsHangFromAWornToolbelt() => fixture.Run.Assert("toolbelt.worn");
    [Fact] public void ClickingAToolTakesTheTool() => fixture.Run.Assert("toolbelt.take");
    [Fact] public void AToolGoesInTheLoopThatWasClicked() => fixture.Run.Assert("toolbelt.loop");
    [Fact] public void ABeltPutBackOnGivesItsSwordBack() => fixture.Run.Assert("belt.back");
}

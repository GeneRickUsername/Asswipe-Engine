using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class HullEditorRun
{
    public readonly ScenarioRun Run = new("hull-editor", ScenarioRun.Timeout(4));
}

/// <summary>The Hull Editor in the game: every stamp on every hull, moving and changing them with the mouse, saving, and using the doors.</summary>
[Trait("Category", "Integration")]
public sealed class HullEditorTests(HullEditorRun fixture) : IClassFixture<HullEditorRun>
{
    private readonly ScenarioRun _run = fixture.Run;

    [Fact] public void EveryStampGoesIntoEveryHull() { _run.Assert("stamps"); _run.Assert("hulls"); }

    [Fact] public void TheMouseStampsPicksAndMoves() { _run.Assert("click"); _run.Assert("drag"); _run.Assert("copy"); _run.Assert("drag.house"); _run.Assert("house.stays"); _run.Assert("house.level"); }

    [Fact] public void TheButtonsChangeWhatIsPicked() { _run.Assert("slider"); _run.Assert("choices"); _run.Assert("undo"); _run.Assert("remove"); _run.Assert("plate"); _run.Assert("points"); }

    [Fact] public void ASavedHullIsAPartOfTheFactoryFloor() { _run.Assert("save"); _run.Assert("save.taken"); _run.Assert("factory"); }

    [Fact] public void StampedDoorsAreSolidUntilTheyAreOpened() { _run.Assert("lids"); _run.Assert("lids.drawn"); _run.Assert("door.shut"); _run.Assert("door.opens"); _run.Assert("door.shuts"); _run.Assert("lids.gone"); }

    [Fact] public void ExampleHullsAreWhole() => _run.Assert("examples");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.Equal(0, _run.ExitCode);
}

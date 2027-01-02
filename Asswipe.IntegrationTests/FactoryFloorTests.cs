using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The Factory Floor in the game: one root, branches that move whole, undo, saving the tree and launching.</summary>
[Trait("Category", "Integration")]
public sealed class FactoryFloorTests : IClassFixture<FactoryFloorRun>
{
    private readonly ScenarioRun _run;
    public FactoryFloorTests(FactoryFloorRun fixture) => _run = fixture.Run;

    [Fact] public void TheScreenFitsASmallWindow() => _run.Assert("screen.fits");

    [Fact] public void TypedValuesCountOnClickingAway() => _run.Assert("typed");

    [Fact] public void TheFirstPartIsTheRoot() => _run.Assert("root");

    [Fact] public void SymmetryCopiesWhatHangsOnACopy() { _run.Assert("mirror"); _run.Assert("mirror.children"); }

    [Fact] public void ABranchMovesWhole() { _run.Assert("putback"); _run.Assert("move.branch"); }

    [Fact] public void EveryChangeCanBeUndone() { _run.Assert("undo"); _run.Assert("undo.delete"); }

    [Fact] public void LoosePartsAreNotInTheCraft() { _run.Assert("loose"); _run.Assert("attach.loose"); }

    [Fact] public void LeavingAsksFirst() => _run.Assert("leave.asks");

    [Fact] public void TheTreeIsSaved() { _run.Assert("save.tree"); _run.Assert("reroot"); }

    [Fact] public void OldCraftsKeepEverything() { _run.Assert("old.delete"); _run.Assert("old.kept"); }

    [Fact] public void LaunchSeatsThePlayer() { _run.Assert("launch"); _run.Assert("launch.seat"); }
}

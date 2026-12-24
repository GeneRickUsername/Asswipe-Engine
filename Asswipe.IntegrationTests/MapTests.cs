using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Map loading and the Map Editor in the real game.</summary>
public sealed class MapTests : IClassFixture<MapRun>
{
    private readonly ScenarioRun _run;
    public MapTests(MapRun fixture) => _run = fixture.Run;

    [Fact] public void EveryEntityOfTheArenaSpawnsWithItsUid() { _run.Assert("load"); _run.Assert("load.uids"); _run.Assert("load.overrides"); }

    [Fact] public void TheStarsAreAlwaysThere() => _run.Assert("stars");

    [Fact] public void AMapHasNoGravityOfItsOwn() => _run.Assert("gravity.none");

    [Fact] public void ReloadingStartsOver() { _run.Assert("reload"); _run.Assert("leave"); }

    [Fact] public void MapInitFillsTheSpawnPoints() { _run.Assert("init.foes"); _run.Assert("init.editor-none"); }

    [Fact] public void TheEditorSavesOnlyOverrides() { _run.Assert("editor.add"); _run.Assert("editor.edit"); _run.Assert("editor.revert"); }

    [Fact] public void SavingAndReloadingKeepsUids() { _run.Assert("save"); _run.Assert("save.uids"); _run.Assert("save.no-reuse"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

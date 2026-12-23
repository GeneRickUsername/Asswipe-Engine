using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Restarting a map removes what was placed or dropped during the session.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class MapRestartTests : IClassFixture<MapRestartRun>
{
    private readonly ScenarioRun _run;
    public MapRestartTests(MapRestartRun fixture) => _run = fixture.Run;

    [Fact] public void ConsoleSpawnIsRemoved() { _run.Assert("arena"); _run.Assert("placed"); _run.Assert("restart.placed-gone"); }

    [Fact] public void DroppedWeaponIsRemoved() { _run.Assert("dropped"); _run.Assert("restart.dropped-gone"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

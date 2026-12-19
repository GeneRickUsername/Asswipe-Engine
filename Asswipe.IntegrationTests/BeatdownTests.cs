using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

public sealed class BeatdownTests : IClassFixture<BeatdownRun>
{
    private readonly ScenarioRun _run;
    public BeatdownTests(BeatdownRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithFoes() { _run.Assert("arena"); _run.Assert("foes"); }

    [Fact] public void FoeKeepsItsDistance() { _run.Assert("keep.backs-off"); _run.Assert("keep.distance"); _run.Assert("keep.steps-in"); }

    [Fact] public void FoeBeatsDownThePlayer() { _run.Assert("player.targeted"); _run.Assert("player.closes-in"); _run.Assert("player.kicked"); _run.Assert("player.stays-up"); }

    [Fact] public void BeatdownKicksLand() => _run.Assert("player.lands");

    [Fact] public void FoeBeatsDownADownedAlly() { _run.Assert("ally.targeted"); _run.Assert("ally.kicked"); }

    [Fact] public void FoeLeavesAnAllyBeOnceItIsUp() => _run.Assert("ally.spared-when-up");

    [Fact] public void AllyThatStrikesBecomesATarget() => _run.Assert("grudge.turns");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


using System.Diagnostics;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class PainTests : IClassFixture<PainRun>
{
    private readonly ScenarioRun _run;
    public PainTests(PainRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void SmallBlowNeverRolls() => _run.Assert("small.no-roll");

    [Fact] public void PainSlowsTheBodyAndDropsIt() { _run.Assert("pain.rolled"); _run.Assert("pain.slower"); _run.Assert("pain.weakens"); _run.Assert("pain.cannot-press"); _run.Assert("pain.goes-down"); _run.Assert("pain.ends"); }

    [Fact] public void KnockoutBalancesOnFadingMuscleThenFallsAndStaysDown() { _run.Assert("ko.rolled"); _run.Assert("ko.balances"); _run.Assert("ko.arms-do-nothing"); _run.Assert("ko.muscle-fades"); _run.Assert("ko.falls-and-stays"); _run.Assert("ko.stays-down"); }

    [Fact] public void PainAndKnockoutStopActing() { _run.Assert("pain.cannot-act"); _run.Assert("ko.cannot-act"); }

    [Fact] public void WakingBodyGetsUp() => _run.Assert("ko.wakes-and-gets-up");

    [Fact] public void LowOxygenRollsEveryTenSeconds() => _run.Assert("oxygen.rolls-every-10s");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


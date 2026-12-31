using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The attack button in play (Arena): held it strikes and keeps striking, let go early it feints.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other
public sealed class HoldToStrikeTests : IClassFixture<HoldToStrikeRun>
{
    private readonly ScenarioRun _run;
    public HoldToStrikeTests(HoldToStrikeRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoads() => _run.Assert("arena");
    [Fact] public void HeldPressStrikes() => _run.Assert("hold.strikes");
    [Fact] public void EarlyReleaseFeints() => _run.Assert("release.feints");
    [Fact] public void FeintComesBackSmoothly() => _run.Assert("release.smooth");
    [Fact] public void HoldingKeepsStriking() => _run.Assert("hold.repeats");
    [Fact] public void LettingGoStops() => _run.Assert("release.stops");
    [Fact] public void PressWithoutAButtonGoesThrough() => _run.Assert("press.commits");
    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Out of guard, binds and grapples in play (Arena), each alone and all three at once.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other
public sealed class CloseQuartersTests : IClassFixture<CloseQuartersRun>
{
    private readonly ScenarioRun _run;
    public CloseQuartersTests(CloseQuartersRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }
    [Fact] public void MissedStrikeCostsTheGuard() => _run.Assert("guard.missed");
    [Fact] public void PenaltyDoesNotStack() => _run.Assert("guard.no-stack");
    [Fact] public void ValidGuardTakesThePenaltyOff() => _run.Assert("guard.recovers");
    [Fact] public void OnlyADisplacingBlockCostsTheGuard() => _run.Assert("guard.displaced");
    [Fact] public void FastContactBounces() => _run.Assert("bind.bounces");
    [Fact] public void SlowContactBinds() => _run.Assert("bind.starts");
    [Fact] public void ContactStaysAndSlides() => _run.Assert("bind.contact");
    [Fact] public void OnlyTheBoundArmIsTaken() => _run.Assert("bind.limbs");
    [Fact] public void FreeLimbStrikesFromTheBind() => _run.Assert("bind.free-strike");
    [Fact] public void WonBindOpensTheLoser() => _run.Assert("bind.won");
    [Fact] public void AllThreeAtOnce() => _run.Assert("all.together");
    [Fact] public void GrabTakesTheWeaponWristThroughTheHands() => _run.Assert("grab.wrist");
    [Fact] public void HeldWristLeavesTheOtherLimbs() => _run.Assert("grab.limbs");
    [Fact] public void HeldFighterStrikesWithAnotherLimb() => _run.Assert("grab.free-strike");
    [Fact] public void HeldFighterBreaksFree() => _run.Assert("grab.break-free");
    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

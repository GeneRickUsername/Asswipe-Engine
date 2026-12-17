using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the binds scenario once for all the bind and block tests.</summary>
public sealed class BindRun
{
    public readonly ScenarioRun Run = new("binds", ScenarioRun.Timeout(10));
}

/// <summary>
/// Binds and blocks (Arena): block poses in the combat graph picked by the blow's height (high, mid, low, with the
/// strike picker's fallback), binds that snap to a socket facing out along the guard's surface and are pushed off by the
/// block (fists and swords alike), and strikes that lock the spot they go for in world space.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other
public sealed class BindTests : IClassFixture<BindRun>
{
    private readonly ScenarioRun _run;
    public BindTests(BindRun fixture) => _run = fixture.Run;

    [Fact] public void BlockPosesAreInTheGraphs() => _run.Assert("blocks.in-graph");

    [Fact] public void BlockIsPickedByHeightAndSide() => _run.Assert("blocks.by-height");

    [Fact] public void BusyLimbHandsTheBlockToTheOtherSide() => _run.Assert("blocks.busy-side");

    [Fact] public void BlockFallsBackLikeStrikes() => _run.Assert("blocks.fallback");

    [Fact] public void SwordHasItsOwnBlocks() => _run.Assert("blocks.sword");

    [Fact] public void SocketFacesOutAlongTheSurfaceNormal() => _run.Assert("socket.normal");

    [Fact] public void PushOffGoesTheWayTheBlockSays() => _run.Assert("deflect.directions");

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void DefenderPicksABlockPose() => _run.Assert("play.block-picked");

    [Fact] public void BlockedCrossBindsOnTheForearm() { _run.Assert("play.bind"); _run.Assert("play.socket-faces-out"); }

    [Fact] public void StrikingHandSnapsToTheSocket() => _run.Assert("play.hand-on-socket");

    [Fact] public void BlockPushesTheBoundBlowOff() { _run.Assert("play.deflect"); _run.Assert("play.block-follows"); }

    [Fact] public void StrikeLocksItsTargetInTheWorld() => _run.Assert("lock.world");

    [Fact] public void SwordsBindOnTheBlade() => _run.Assert("blade.bind");
    [Fact] public void ArmedBlockHoldsTheWeaponsGuardPose() => _run.Assert("blade.guard-pose");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

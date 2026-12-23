using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The block station map in the real game.</summary>
public sealed class BlockStationTests : IClassFixture<BlockRun>
{
    private readonly ScenarioRun _run;
    public BlockStationTests(BlockRun fixture) => _run = fixture.Run;

    [Fact] public void TheStationLoadsWithItsRooms() { _run.Assert("load"); _run.Assert("rooms"); }

    [Fact] public void ItIsDrawnAndSolid() { _run.Assert("view"); _run.Assert("solid"); _run.Assert("stand"); }

    [Fact] public void AltClickOpensAndShutsADoorInReach() { _run.Assert("door.click"); _run.Assert("door.far"); _run.Assert("door.behind"); }

    [Fact] public void TheAirlockEmptiesAloneThroughItsOuterDoor() => _run.Assert("airlock");

    [Fact] public void BreakingAWallOpensItAndTheRoomDrains() { _run.Assert("break"); _run.Assert("drain"); }

    [Fact] public void PeopleBuildAndTakeApartByHand() { _run.Assert("build.up"); _run.Assert("build.down"); _run.Assert("build.ship"); _run.Assert("build.skill"); _run.Assert("build.machine"); }

    [Fact] public void LeavingTheMapRemovesIt() => _run.Assert("leave");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

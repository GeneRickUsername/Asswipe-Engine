using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the parry scenario once for all the block and parry tests.</summary>
public sealed class ParryRun
{
    public readonly ScenarioRun Run = new("parry", ScenarioRun.Timeout(10));
}

/// <summary>
/// Blocks and parries (Arena): block poses in the combat graph picked by the blow's height; the weapons' second-order
/// springs (heavy ones come back slower, the knock is clamped, stable at any frame time); the parry's timing and its one
/// velocity kick; zone against zone in a clash (weapons and fists hurt each other by material); and in play a blow parried on
/// its own, the attacker's weapon knocked off its line (not thrown, not frozen) until its spring brings it home, the riposte
/// window, and strikes that lock the spot they go for in world space.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other
public sealed class ParryTests : IClassFixture<ParryRun>
{
    private readonly ScenarioRun _run;
    public ParryTests(ParryRun fixture) => _run = fixture.Run;

    [Fact] public void BlockPosesAreInTheGraphs() => _run.Assert("blocks.in-graph");
    [Fact] public void BlockIsPickedByHeightAndSide() => _run.Assert("blocks.by-height");
    [Fact] public void BusyLimbHandsTheBlockToTheOtherSide() => _run.Assert("blocks.busy-side");
    [Fact] public void BlockFallsBackLikeStrikes() => _run.Assert("blocks.fallback");
    [Fact] public void SwordHasItsOwnBlocks() => _run.Assert("blocks.sword");

    [Fact] public void HeavyWeaponsComeBackSlower() => _run.Assert("spring.heavy-slower");
    [Fact] public void SpringPeakMatchesItsPrediction() => _run.Assert("spring.peak");
    [Fact] public void SpringIsStableAtAnyFrameTime() => _run.Assert("spring.stable");
    [Fact] public void UntouchedWeaponStaysOnItsPose() => _run.Assert("spring.rest");
    [Fact] public void ResponseDipsAgainstTheMotion() => _run.Assert("spring.anticipation");

    [Fact] public void ParryTimingRanksEarlyMeetingAndLate() => _run.Assert("parry.timing");
    [Fact] public void ParryIsOneKickIntoTheAttackersWeapon() => _run.Assert("parry.exchange");
    [Fact] public void ParryIsSubtle() => _run.Assert("parry.subtle");
    [Fact] public void BlockPoseSetsTheDirection() => _run.Assert("parry.directions");
    [Fact] public void StrongerAttackersCarryThrough() => _run.Assert("parry.strength");
    [Fact] public void RiposteComesFromTheParryingHand() => _run.Assert("riposte.hand");

    [Fact] public void ServerAgreesWhenBothClientsAgree() => _run.Assert("audit.agree");
    [Fact] public void ServerRefusesImpossibleContacts() => _run.Assert("audit.implausible");
    [Fact] public void ServerNoticesClientsThatDisagree() => _run.Assert("audit.disagree");
    [Fact] public void ServerMarksOnlyClientsThatMostlyFail() => _run.Assert("audit.suspect");
    [Fact] public void LoneReportsStandOnTheirOwn() => _run.Assert("audit.unpaired");

    [Fact] public void ZonesFollowTheMoveAndTheWeapon() => _run.Assert("zones.defaults");
    [Fact] public void BladesNickEachOther() => _run.Assert("clash.edge-on-edge");
    [Fact] public void BladeCutsABareForearm() => _run.Assert("clash.edge-on-arm");
    [Fact] public void FistOnBladeIsCut() => _run.Assert("clash.fist-on-edge");
    [Fact] public void FistsBruiseEachOther() => _run.Assert("clash.fist-on-fist");
    [Fact] public void WeaponDataLivesOnItsEntity() => _run.Assert("weapon.entity-data");
    [Fact] public void FloorWeaponIsTakenWithinReach() => _run.Assert("world.pickup");
    [Fact] public void HandsHoldItemsAndRunOut() => _run.Assert("hands.hold");
    [Fact] public void HammerBreaksAHand() => _run.Assert("clash.hammer-on-hand");

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }
    [Fact] public void DefenderPicksABlockPose() => _run.Assert("play.block-picked");
    [Fact] public void BlowIsParriedAutomatically() => _run.Assert("play.parry");
    [Fact] public void NoBindNobodyHeldOrStaggered() => _run.Assert("play.no-bind");
    [Fact] public void AttackersWeaponIsKnockedOffItsLine() => _run.Assert("play.knocked-off-line");
    [Fact] public void SpringBringsTheWeaponHome() => _run.Assert("play.recovers");
    [Fact] public void AttackersWeaponTrailsItsSwing() => _run.Assert("spring.attacker-trail");
    [Fact] public void DefenderGetsTheRiposteWindow() => _run.Assert("play.riposte-window");
    [Fact] public void DefenderIsNotThrown() => _run.Assert("play.not-thrown");
    [Fact] public void FistOnFistDoesNotStumble() => _run.Assert("play.no-stumble");
    [Fact] public void LaunchBlowIsAHardStumble() => _run.Assert("hit.hard-stumble");
    [Fact] public void StrikeLocksItsTargetInTheWorld() => _run.Assert("lock.world");

    [Fact] public void DrawnSwordHasItsEdgeAndPommelShapes() => _run.Assert("shapes.world");
    [Fact] public void LeaderRipostesOutOfTheBind() => _run.Assert("bind.riposte");
    [Fact] public void StrongerPusherTurnsTheBind() => _run.Assert("bind.contest-turns");
    [Fact] public void BindMovesAlongTheBlade() => _run.Assert("bind.location");
    [Fact] public void BindAtItsLimitDisarmsTheLoser() => _run.Assert("bind.disarm");

    [Fact] public void ArmedBlockHoldsTheWeaponsGuardPose() => _run.Assert("blade.guard-pose");
    [Fact] public void SwordsParryEdgeOnEdge() => _run.Assert("blade.parry");
    [Fact] public void ClashWearIsTalliedNotApplied() => _run.Assert("blade.wear");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

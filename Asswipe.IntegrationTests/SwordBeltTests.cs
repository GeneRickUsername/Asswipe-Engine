using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Every human body (the player, the armored foe) wears a sword belt with the sword sheathed on the right hip, drawn from
/// sword.obj with all three of its objects; they still start with their fists, and the bug wears no belt.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class SwordBeltTests : IClassFixture<SwordBeltRun>
{
    private readonly ScenarioRun _run;
    public SwordBeltTests(SwordBeltRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithItsBodies() { _run.Assert("arena"); _run.Assert("bodies"); }

    [Fact] public void PlayerWearsASwordBelt() { _run.Assert("player.belt"); _run.Assert("player.sword-carried"); _run.Assert("player.sword-on-hip"); }

    [Fact] public void FoeWearsASwordBelt() { _run.Assert("foe.belt"); _run.Assert("foe.sword-carried"); _run.Assert("foe.sword-on-hip"); }

    [Fact] public void SwordIsDrawnFromEveryObjectOfItsModel() { _run.Assert("player.sword-model"); _run.Assert("foe.sword-model"); }

    [Fact] public void UnarmedGuardIsUnchanged() { _run.Assert("player.guard"); _run.Assert("foe.guard"); }

    [Fact] public void SwitchBetweenEmptyHands() => _run.Assert("hands.empty-switch");
    [Fact] public void SwordGuardMirrorsOverHalfASecond() => _run.Assert("guard.left-blend");
    [Fact] public void TransferSwordToLeftHand() => _run.Assert("hands.transfer");
<<<<<<< HEAD
    [Fact] public void HelmetRoundTrip() => _run.Assert("wear.Head");
    [Fact] public void BreastplateRoundTrip() => _run.Assert("wear.Chest");
    [Fact] public void ReequipAtWaist() => _run.Assert("wear.reequip");
    [Fact] public void ClickWithOccupiedHand() => _run.Assert("item.use");
    [Fact] public void RestoredScabbardStoresWeapon() => _run.Assert("item.stow");
=======
    [Fact] public void ReachingStopsGuarding() => _run.Assert("reach.no-guard");
>>>>>>> f612d509335bbd1d3fa475b9639f6c3bffbde40a
    [Fact] public void RemoveEmptyBelt() => _run.Assert("wear.belt");
    [Fact] public void BagGridSurvivesRemoval() => _run.Assert("bag.grid");
    [Fact] public void OpenAndRemoveBag() => _run.Assert("wear.bag");
    [Fact] public void OpposedBagActions() => _run.Assert("wear.opposed");
    [Fact] public void OwnBeltNeedsNoContest() => _run.Assert("belt.click");
    [Fact] public void LeavingReachCancelsBeforeRolling() => _run.Assert("belt.cancel");
    [Fact] public void OtherBeltUsesUnmodifiedObservation() => _run.Assert("belt.contest");
    [Fact] public void PickpocketAgainstActiveHand() => _run.Assert("hands.contest");
    [Fact] public void BeltTransfersSameSword() => _run.Assert("belt.transfer");

    [Fact] public void BugWearsNoBelt() => _run.Assert("bug.no-belt");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");

    /// <summary>The model on its own (no game): three objects, every face counted.</summary>
    [Fact]
    public void SwordModelHasThreeObjects()
    {
        string path = Path.Combine(ScenarioRun.RepositoryRoot(), SwordBeltScenarios.SwordModel);
        Assert.Equal(3, SwordBeltScenarios.ObjObjects(path));
        Assert.True(SwordBeltScenarios.ObjTriangles(path) > 0);
    }
}


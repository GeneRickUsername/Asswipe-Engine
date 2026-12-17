using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the sword belt scenario once for all the sword belt tests.</summary>
public sealed class SwordBeltRun
{
    public readonly ScenarioRun Run = new("sword-belt", ScenarioRun.Timeout(6));
}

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

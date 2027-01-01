using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Automatic blocking against the combat styles' blows (Arena): the right limb comes up by itself.</summary>
[Trait("Category", "Integration")]
public sealed class AutoBlockTests : IClassFixture<AutoBlockRun>
{
    private readonly ScenarioRun _run;
    public AutoBlockTests(AutoBlockRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }
    [Fact] public void PunchesAreBlockedWithAnArm() { _run.Assert("punch.blocked"); _run.Assert("hook.blocked"); }
    [Fact] public void TheArmOnTheBlowsSideComesUp() => _run.Assert("side.follows-hand");
    [Fact] public void LowKickIsMetWithAShin() => _run.Assert("low-kick.checked");
    [Fact] public void HighKickIsMetWithAnArm() => _run.Assert("high-kick.blocked");
    [Fact] public void SwordCutsAreMetWithTheSword() { _run.Assert("sword.blocked"); _run.Assert("sword-low.blocked"); }
    [Fact] public void TurnedOffItStaysDown() => _run.Assert("switch.off");
    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

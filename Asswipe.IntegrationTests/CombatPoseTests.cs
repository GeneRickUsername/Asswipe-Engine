using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// The fists' poses in the real game (Arena): the striking hand makes the fist its attack pose bakes in, and a move's
/// own turn of the head and chest is kept as an offset on top of the head look.
/// </summary>
[Trait("Category", "Integration")]
public sealed class CombatPoseTests : IClassFixture<CombatPoseRun>
{
    private readonly ScenarioRun _run;
    public CombatPoseTests(CombatPoseRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); _run.Assert("rig"); }

    [Fact] public void ClimbPoseIsTunedByThePrototype() => _run.Assert("climb.config");

    [Fact] public void WallRunPoseIsTunedByThePrototype() => _run.Assert("wallrun.config");

    [Fact] public void BlockLimbsAreTunedByThePrototype() => _run.Assert("defense.config");

    [Fact] public void GroundingIsTunedByThePrototype() => _run.Assert("grounding.config");

    [Fact] public void GuardIsTunedByThePrototype() => _run.Assert("guard.config");

    [Fact] public void LedgePoseIsTunedByThePrototype() => _run.Assert("ledge.config");

    [Fact] public void JumpLeanAndWallAvoidanceAreTunedByThePrototype() { _run.Assert("jumplean.config"); _run.Assert("wallavoid.config"); }

    [Fact] public void JabMakesAFist() => _run.Assert("jab.fist");

    [Fact] public void CrossMakesAFist() => _run.Assert("cross.fist");

    [Fact] public void JabKeepsItsHeadOffset() { _run.Assert("jab.head-offset"); _run.Assert("jab.head-follows-move"); }

    [Fact] public void CrossKeepsItsHeadOffset() { _run.Assert("cross.head-offset"); _run.Assert("cross.head-follows-move"); }

    [Fact] public void AlternateGuardKeepsItsHipTurn() { _run.Assert("guardalt.active"); _run.Assert("guardalt.hips"); }

    [Fact] public void AlternateGuardFeetTakeItsStance() => _run.Assert("guardalt.stance-feet");

    [Fact] public void AlternateGuardLegsSetItsHeight() => _run.Assert("guardalt.feet-grounded");

    [Fact] public void MovingInTheCombatStanceShuffles() => _run.Assert("shuffle.forward");

    [Fact] public void HeadOffsetLetsGoAfterTheMove() { _run.Assert("jab.offset-clears"); _run.Assert("cross.offset-clears"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


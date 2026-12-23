using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// The active-ragdoll balance (Capture Point stepping, impact compliance, fall and recovery) in the real game: a foe in
/// the Arena is hit and has to deal with it.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class BalanceTests : IClassFixture<BalanceRun>
{
    private readonly ScenarioRun _run;
    public BalanceTests(BalanceRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void LightTapDoesNotStumble() { _run.Assert("tap.no-stumble"); _run.Assert("tap.upright"); }

    [Fact] public void SolidBlowStumblesIntoCatchSteps() { _run.Assert("solid.stumbles"); _run.Assert("solid.steps"); }

    [Fact] public void SolidBlowComesToRestOnItsFeet() { _run.Assert("solid.caught"); _run.Assert("solid.legs-hold"); }

    [Fact] public void MusclesDampTheBlowWhileTheCoMIsInTheSupportPrism() => _run.Assert("solid.damped-in-support");
    [Fact] public void BalanceHandsTheLimbsBackToAnimation() => _run.Assert("solid.chains-released");

    [Fact] public void StruckLimbGoesCompliant() => _run.Assert("kick.compliance");

    [Fact] public void ThighKickStepsAndStaysUp() { _run.Assert("kick.steps"); _run.Assert("kick.stays-up"); }

    [Fact] public void KnockdownBlowKeepsStepping() => _run.Assert("knockdown.keeps-stepping");

    [Fact] public void KnockdownBlowRecoversOrGetsUp() => _run.Assert("knockdown.recovers");

    [Fact] public void GettingUpInMidAirKeepsTheMomentum() { _run.Assert("air-getup.momentum"); _run.Assert("air-getup.in-air"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

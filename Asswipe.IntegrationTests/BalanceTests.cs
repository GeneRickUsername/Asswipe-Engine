using System.Diagnostics;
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

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Blood in the real game: drops pooling where they land, tiny puddles drying up, fluid on the skin.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)

/// <summary>Pressing a wound in a fight: the press owns the arms over the guard and the punches, and tucks the hurt arm in.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)

/// <summary>Aggressive enemy brains: they kick a fighter on the floor (the player or their own ally) and turn on an ally that strikes them.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)

/// <summary>Pain, knockouts and low oxygen in the real game: the rolls set the states, the states change the body.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)



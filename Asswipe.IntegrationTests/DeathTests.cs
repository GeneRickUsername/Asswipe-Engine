using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>
/// Death in the real game: the brain at 0% is the one death, oxygen is the share of the bloodstream that carries it, organs
/// starve and are worn by overpressure, pain shock slows them, the stomach and liver work the fluids, the limbs run on the
/// blood's oxygen, and a dead player flies as a ghost.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class DeathTests : IClassFixture<DeathRun>
{
    private readonly ScenarioRun _run;
    public DeathTests(DeathRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void TheBrainAtZeroIsTheOneDeathAndItIsPermanent() { _run.Assert("brain.alive"); _run.Assert("brain.zero-kills"); _run.Assert("brain.permanent"); _run.Assert("brain.restore-revives"); }

    [Fact] public void NothingElseKillsDirectly() => _run.Assert("death.no-direct-cause");

    [Fact] public void NothingBleedsWhenTheBloodIsGone() => _run.Assert("bleeding.stops-with-no-blood");

    [Fact] public void StarvedOrgansEndInTheBrain() => _run.Assert("starvation.kills-through-the-brain");

    [Fact] public void DilutedBloodSuffocates() { _run.Assert("oxygen.dilution-suffocates"); _run.Assert("oxygen.recovers"); }

    [Fact] public void PainShockCutsOrganEfficiencyOnly() { _run.Assert("shock.cuts-efficiency"); _run.Assert("shock.ends-with-pain"); }

    [Fact] public void OverpressureHurtsOrgansAndLimbsPastAFewHundredMillilitres() { _run.Assert("overpressure.little-is-fine"); _run.Assert("overpressure.litres-hurt-organs"); _run.Assert("overpressure.hurts-limbs"); }

    [Fact] public void StomachDigestsAndKeepsTheAcidInside() { _run.Assert("stomach.digests-into-nutrients"); _run.Assert("stomach.keeps-the-acid-inside"); _run.Assert("stomach.destroyed-does-nothing"); }

    [Fact] public void LiverFiltersToxinsAndSpillsThem() { _run.Assert("liver.filters-and-spills"); _run.Assert("liver.destroyed-filters-nothing"); }

    [Fact] public void LimbsRunOnTheBloodsOxygen() { _run.Assert("limbs.component"); _run.Assert("limbs.attack-costs-linear"); _run.Assert("limbs.mashing-winds-them"); _run.Assert("limbs.organs-served-first"); _run.Assert("limbs.rest-recovers"); }

    [Fact] public void DeadPlayerBecomesAGhostCamera() { _run.Assert("ghost.off-while-alive"); _run.Assert("ghost.on-when-dead"); _run.Assert("ghost.off-after-revive"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


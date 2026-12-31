using System.Diagnostics;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class FluidTests : IClassFixture<FluidRun>
{
    private readonly ScenarioRun _run;
    public FluidTests(FluidRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void FluidEffectsLoadFromYaml() => _run.Assert("effects.loaded");

    [Fact] public void NutrientsMakeBloodFromWater() => _run.Assert("effects.regen");

    [Fact] public void NutrientsHealHurtLimbs() => _run.Assert("effects.heal");

    [Fact] public void DirectedEffectSkipsEntityWithoutTheComponent() => _run.Assert("effects.directed");

    [Fact] public void PlainFluidContainerDoesNotMetabolize() => _run.Assert("effects.containers-only");

    [Fact] public void StomachContainerIsAttachedToItsOrgan() => _run.Assert("leak.attached");

    [Fact] public void TornStomachLeaksIntoTheBlood() => _run.Assert("leak.into-blood");

    [Fact] public void AcidInTheBloodHurtsAndDamagesOrgans() => _run.Assert("leak.acid-hurts");

    [Fact] public void BloodDropsPoolAndVanishOnLanding() { _run.Assert("drops.emitted"); _run.Assert("drops.pool"); _run.Assert("drops.vanish"); }

    [Fact] public void LandedDropsStayAndPoolsSpread() { _run.Assert("spill.kept"); _run.Assert("spill.spreads"); }

    [Fact] public void TheShadersFieldMatchesTheOneInCSharp() => _run.Assert("glob.field");

    [Fact] public void PoolsAreDrawnAtTheirLevelOncePerPixel() { _run.Assert("glob.pool"); _run.Assert("glob.under"); }

    [Fact] public void CoveredFloorIsDrawnWithoutGaps() => _run.Assert("glob.film");

    [Fact] public void PuddlesAndPoolsAreDrawnInTheGame() { _run.Assert("glob.drawn"); _run.Assert("glob.pools"); }

    [Fact] public void AMopSoaksUpBloodAndWringsOutIntoABucket() { _run.Assert("clean.held"); _run.Assert("clean.mop"); _run.Assert("clean.wring"); }

    [Fact] public void AHeapLiftsWhoStandsThere() => _run.Assert("pile.lifts");

    [Fact] public void BoardWorkGoesByToolRatings() { _run.Assert("tool.wrong"); _run.Assert("tool.screws"); _run.Assert("tool.knife-cuts-wires"); }

    [Fact] public void AMasterworkKnifeCountsForAllFourNumbers() => _run.Assert("quality.counts");

    [Fact] public void SkinFluidIsAmountInBAndTypeInA() { _run.Assert("skin.painted"); _run.Assert("skin.channels"); }

    [Fact] public void SkinFluidFillsToCapacityAndOverflowsAsDrops() { _run.Assert("skin.fills-to-capacity"); _run.Assert("skin.overflow-drops"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


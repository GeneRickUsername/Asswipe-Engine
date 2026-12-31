using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Blood and water on two bodies.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class SkinFluidPlayTests : IClassFixture<SkinFluidRun>
{
    private readonly ScenarioRun _run;
    public SkinFluidPlayTests(SkinFluidRun fixture) => _run = fixture.Run;

    [Fact] public void WaterRuns() { _run.Assert("skin.arena"); _run.Assert("skin.water-runs"); }

    [Fact] public void BodiesApartShareNothing() => _run.Assert("skin.apart");

    [Fact] public void WhatLeavesOneArrivesOnTheOther() { _run.Assert("skin.crosses"); _run.Assert("skin.nothing-lost"); }

    [Fact] public void WaterWashesBloodOff() => _run.Assert("skin.washes");

    [Fact] public void ADropLandsOnSkin() => _run.Assert("skin.lands");
}

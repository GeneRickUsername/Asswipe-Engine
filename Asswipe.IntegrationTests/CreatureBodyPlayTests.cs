using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>A creature that is joined from parts, shot, bleeding and falling in the game.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CreatureBodyPlayTests : IClassFixture<CreatureBodyRun>
{
    private readonly ScenarioRun _run;
    public CreatureBodyPlayTests(CreatureBodyRun fixture) => _run = fixture.Run;

    [Fact] public void ItGetsItsBodyFromItsParts() { _run.Assert("body.arena"); _run.Assert("body.parts"); }

    [Fact] public void BloodRunsFromOnePartOntoTheNext() => _run.Assert("body.blood-crosses");

    [Fact] public void ItIsHitWhereItIsShot() { _run.Assert("body.arm-shot"); _run.Assert("body.heart-shot"); }

    [Fact] public void ItFallsAndDies() { _run.Assert("body.falls"); _run.Assert("body.dies"); }
}

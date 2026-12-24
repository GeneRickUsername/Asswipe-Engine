using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>A creature on six legs that walks up to the player and bites.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CreatureWalkPlayTests : IClassFixture<CreatureWalkRun>
{
    private readonly ScenarioRun _run;
    public CreatureWalkPlayTests(CreatureWalkRun fixture) => _run = fixture.Run;

    [Fact] public void ItStandsOnAllItsLegs() { _run.Assert("walk.arena"); _run.Assert("walk.legs"); _run.Assert("walk.stands"); }

    [Fact] public void ItWalksWithoutSliding() { _run.Assert("walk.goes"); _run.Assert("walk.feet"); _run.Assert("walk.whole"); }

    [Fact] public void ItBites() { _run.Assert("walk.bites"); _run.Assert("walk.on-its-feet"); }
}

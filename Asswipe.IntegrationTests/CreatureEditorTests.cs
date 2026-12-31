using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The Creature Editor in the game: putting organs in, sizing them, and hitting them after.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CreatureEditorTests : IClassFixture<CreatureEditorRun>
{
    private readonly ScenarioRun _run;
    public CreatureEditorTests(CreatureEditorRun fixture) => _run = fixture.Run;

    [Fact] public void ItOpensWithTheOrgansOfTheCreature() { _run.Assert("editor"); _run.Assert("organs.loaded"); _run.Assert("panel.fits"); }

    [Fact] public void AnOrganGoesIntoTheBodyUnderTheMouse() { _run.Assert("place.inside"); _run.Assert("place.nothing-there"); _run.Assert("place.pair"); }

    [Fact] public void ClippingIsFound() { _run.Assert("clip.small-fits"); _run.Assert("clip.skin"); _run.Assert("clip.organ"); }

    [Fact] public void TheOtherSideFollows() => _run.Assert("mirror.follows");

    [Fact] public void AShotFindsABiggerOrgan() { _run.Assert("shot.editor"); _run.Assert("save.new"); _run.Assert("shot.game"); }

    [Fact] public void ACreatureJoinedFromPartsLoads() { _run.Assert("joined.loaded"); _run.Assert("joined.arm"); }
}

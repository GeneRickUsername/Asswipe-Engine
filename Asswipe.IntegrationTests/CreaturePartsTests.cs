using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The body part editor in the game: putting parts on, changing them, and what comes out.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class CreaturePartsTests : IClassFixture<CreaturePartsRun>
{
    private readonly ScenarioRun _run;
    public CreaturePartsTests(CreaturePartsRun fixture) => _run = fixture.Run;

    [Fact] public void ItOpensWithTheParts() { _run.Assert("parts.loaded"); _run.Assert("parts.panel"); }

    [Fact] public void APartGoesOnWhereTheMouseIs() { _run.Assert("parts.add"); _run.Assert("parts.move"); _run.Assert("parts.pick"); }

    [Fact] public void TheSkinFollowsThePart() { _run.Assert("parts.transform"); _run.Assert("parts.problem"); }

    [Fact] public void ClayIsShaped() => _run.Assert("parts.clay");

    [Fact] public void ItIsPainted() => _run.Assert("parts.paint");

    [Fact] public void ASavedCreatureIsInTheGame() { _run.Assert("parts.save"); _run.Assert("parts.game"); _run.Assert("parts.organs"); }
}

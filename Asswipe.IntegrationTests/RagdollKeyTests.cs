using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The ragdoll key in the real game: going limp, and getting up into the ordinary crouch, stand, flight or float.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class RagdollKeyTests(RagdollKeyRun fixture) : IClassFixture<RagdollKeyRun>
{
    [Fact] public void GoesLimp() { fixture.Run.Assert("load"); fixture.Run.Assert("limp"); }
    [Fact] public void RisesStraightThroughTheCrouch() => fixture.Run.Assert("up");
    [Fact] public void StaysCrouchedWhileCrouchIsHeld() => fixture.Run.Assert("crouch");
    [Fact] public void MovesOffAtOnce() => fixture.Run.Assert("moves");
    [Fact] public void TheCharacterIsWhereItsBodyFell() => fixture.Run.Assert("fell");
    [Fact] public void FliesOnWhenItGetsUpInTheAir() => fixture.Run.Assert("air");
    [Fact] public void DriftsOnWithoutGravity() => fixture.Run.Assert("space");
}

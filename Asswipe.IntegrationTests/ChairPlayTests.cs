using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the chair scenario once for its tests.</summary>
public sealed class ChairRun
{
    public readonly ScenarioRun Run = new("chair", ScenarioRun.Timeout(8));
}

/// <summary>Sitting down, being knocked out and killed in a chair, and getting up, in the running game.</summary>
public sealed class ChairPlayTests(ChairRun fixture) : IClassFixture<ChairRun>
{
    [Fact] public void AltClickWalksUpAndSitsDown() { fixture.Run.Assert("load"); fixture.Run.Assert("sit"); }
    [Fact] public void TheBodyFitsTheChair() => fixture.Run.Assert("pose");
    [Fact] public void MoveKeysDoNotGetUp() => fixture.Run.Assert("keys");
    [Fact] public void NobodyElseFitsInIt() => fixture.Run.Assert("taken");
    [Fact] public void TheChairTakesTheSitterAlong() => fixture.Run.Assert("carried");
    [Fact] public void AHitDoesNotThrowItOut() => fixture.Run.Assert("hit");
    [Fact] public void ItSitsUpAgain() => fixture.Run.Assert("hit.over");
    [Fact] public void TheRagdollKeyWorksInIt() => fixture.Run.Assert("limp");
    [Fact] public void AJumpGetsUp() => fixture.Run.Assert("jump");
    [Fact] public void AltClickGetsUp() => fixture.Run.Assert("click-up");
    [Fact] public void WithoutGravityItWorksToo() => fixture.Run.Assert("floating");
    [Fact] public void WithoutABeltAHitThrowsItOut() => fixture.Run.Assert("no-buckle");
    [Fact] public void TheDeadStayInIt() => fixture.Run.Assert("dead");
    [Fact] public void TheDeadGoWhereItGoes() => fixture.Run.Assert("dead.carried");
}

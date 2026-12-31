using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Alt-click on a machine and two hands on its panel, in the running game.</summary>
public sealed class MachineStandPlayTests(MachineStandRun fixture) : IClassFixture<MachineStandRun>
{
    [Fact] public void AltClickWalksUpAndFacesTheMachine() { fixture.Run.Assert("load"); fixture.Run.Assert("walk.sets-off"); fixture.Run.Assert("walk.arrives"); fixture.Run.Assert("walk.faces"); }

    [Fact] public void AltClickOnTheBoardPanelWalksUpCrouchesAndZoomsIn() { fixture.Run.Assert("board.arrives"); fixture.Run.Assert("board.crouches"); fixture.Run.Assert("board.view"); }

    [Fact] public void AtTheBoardAClickWorksAndAMoveKeyLeaves() { fixture.Run.Assert("board.works"); fixture.Run.Assert("board.swings"); fixture.Run.Assert("board.alt-stays"); fixture.Run.Assert("board.leaves"); }

    [Fact] public void HeldInPlaceNothingMoves() { fixture.Run.Assert("held.board"); fixture.Run.Assert("held.controls"); fixture.Run.Assert("held.too-far"); }

    [Fact] public void EitherHandReachesTheOutermostControls() => fixture.Run.Assert("hands.reach");

    [Fact] public void PushedOffItsPlaceItWalksBack() => fixture.Run.Assert("keeps.place");

    [Fact] public void AMoveKeyCallsItOff() => fixture.Run.Assert("walk.called-off");

    [Fact] public void SwitchingHandsKeepsTheLeverHeldAndBlends() { fixture.Run.Assert("hands.holds"); fixture.Run.Assert("hands.blends"); fixture.Run.Assert("hands.lets-go"); }
}

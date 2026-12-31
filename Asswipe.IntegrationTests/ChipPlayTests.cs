using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Chips in the running game: a PDA, its chip in another one, and the chip printer.</summary>
public sealed class ChipPlayTests(ChipRun fixture) : IClassFixture<ChipRun>
{
    [Fact] public void APdaKeepsNotes() { fixture.Run.Assert("load"); fixture.Run.Assert("pda.starts"); fixture.Run.Assert("pda.lifts"); fixture.Run.Assert("pda.writes"); fixture.Run.Assert("pda.shows"); }

    [Fact] public void NotesGoWithTheChip() => fixture.Run.Assert("chip.moves");

    [Fact] public void APrinterMakesChips() { fixture.Run.Assert("printer.short"); fixture.Run.Assert("printer.prints"); fixture.Run.Assert("printer.done"); fixture.Run.Assert("printer.touch"); }

    [Fact] public void AKeyboardTypesOverItsWire() { fixture.Run.Assert("keyboard.types"); fixture.Run.Assert("keyboard.stops"); }

    [Fact] public void AVendingMachineWantsEnoughMoney() { fixture.Run.Assert("vending.starts"); fixture.Run.Assert("vending.wrong"); fixture.Run.Assert("vending.short"); }

    [Fact] public void AVendingMachineSellsForMoney() { fixture.Run.Assert("vending.coins"); fixture.Run.Assert("vending.sells"); fixture.Run.Assert("vending.empty"); fixture.Run.Assert("vending.change"); }

    [Fact] public void ACashBoxOpensOnlyAfterAPulse() { fixture.Run.Assert("cash.locked"); fixture.Run.Assert("cash.robbed"); fixture.Run.Assert("cash.locks"); }

    [Fact] public void AnUnscrewedCoinHolderKeepsItsCoins() => fixture.Run.Assert("cash.kept");

    [Fact] public void ANumpadAndACoinHolderFitAMachinePeopleBuilt() => fixture.Run.Assert("vending.built");
}

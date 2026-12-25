using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Chips in the running game: a PDA, its chip in another one, and the chip printer.</summary>
public sealed class ChipPlayTests(ChipRun fixture) : IClassFixture<ChipRun>
{
    [Fact] public void APdaKeepsNotes() { fixture.Run.Assert("load"); fixture.Run.Assert("pda.starts"); fixture.Run.Assert("pda.lifts"); fixture.Run.Assert("pda.writes"); fixture.Run.Assert("pda.shows"); }

    [Fact] public void NotesGoWithTheChip() => fixture.Run.Assert("chip.moves");

    [Fact] public void APrinterMakesChips() { fixture.Run.Assert("printer.short"); fixture.Run.Assert("printer.prints"); fixture.Run.Assert("printer.done"); fixture.Run.Assert("printer.touch"); }

    [Fact] public void AKeyboardTypesOverItsWire() { fixture.Run.Assert("keyboard.types"); fixture.Run.Assert("keyboard.stops"); }
}

namespace Asswipe.Shared.Data.Machines;

/// <summary>One thing a hand or a tool does to a machine's board bay, or to the chip of a small device.</summary>
public enum BoardAct : byte
{
    /// <summary>The cover's screw number <see cref="BoardDeed.X"/> comes out, or goes in.</summary>
    ScrewOut, ScrewIn,
    TakeCover, PutCover,
    OpenMount, ShutMount,
    /// <summary>Prying takes time, so it has a start and an end.</summary>
    StartPry, PryOut,
    PutBoard,
    /// <summary>The part in hand goes into the cell at X, Y, or part <see cref="BoardDeed.A"/> comes off.</summary>
    PlacePart, TakePart,
    /// <summary>A wire or an axle from pin A to pin B (see <see cref="Asswipe.Shared.Components.Machines.BoardWire"/>).</summary>
    Join,
    Solder, CutPin, CutWire, Pulse,
    /// <summary>The chip of a device with a <see cref="Asswipe.Shared.Components.Machines.ChipSocketComponent"/>.</summary>
    InsertChip, EjectChip,
}

/// <param name="A">A pin's name, or a part's.</param>
/// <param name="B">The other end of a wire.</param>
/// <param name="Turn">How a chip lies: quarter turns clockwise.</param>
/// <param name="Hand">The hand that takes what comes off (<see cref="Asswipe.Shared.Items.ItemPlacements.HandIndex"/>), or one of <see cref="Asswipe.Shared.Events.Machines.BoardItemMadeEvent"/>'s.</param>
public readonly record struct BoardDeed(BoardAct Act, string A = "", string B = "", int X = 0, int Y = 0, int Turn = 0, int Hand = -1);

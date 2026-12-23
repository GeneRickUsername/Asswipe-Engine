namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// The sheets on a block that is covered side by side (a girder): which sides have one, and which of those are welded.
/// Kept as the block's detail (<see cref="BlockGrid.DetailAt"/>), for the cells that have any.
/// </summary>
public readonly record struct BlockSkin(ushort Value)
{
    private const int WeldedAt = BlockSides.Count;

    /// <summary>Every side covered and welded.</summary>
    public static BlockSkin Whole => new((1 << 2 * BlockSides.Count) - 1);

    public byte Covers => (byte)(Value & BlockSides.All);
    public byte Welds => (byte)(Value >> WeldedAt & BlockSides.All);

    public bool Covered(BlockSide side) => (Covers & side.Bit()) != 0;
    public bool Welded(BlockSide side) => (Welds & side.Bit()) != 0;

    public BlockSkin WithCover(BlockSide side, bool on) => new((ushort)(on ? Value | side.Bit() : Value & ~(side.Bit() | side.Bit() << WeldedAt)));
    public BlockSkin WithWeld(BlockSide side, bool on) => new((ushort)(on ? Value | side.Bit() << WeldedAt : Value & ~(side.Bit() << WeldedAt)));
}

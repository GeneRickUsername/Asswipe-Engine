namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// What one cell holds, in 16 bits: which block (an index into <see cref="BlockGrid.Palette"/>; 0 = empty), the side it
/// sits against, and whether it stands open (doors).
/// </summary>
public readonly record struct Block(ushort Value)
{
    public const int MaxTypes = 1 << 12;
    private const int OpenBit = 1 << 15;

    public static Block Empty => default;

    public Block(int type, BlockSide facing, bool open = false) : this((ushort)(type | (int)facing << 12 | (open ? OpenBit : 0))) { }

    public int Type => Value & (MaxTypes - 1);
    public BlockSide Facing => (BlockSide)(Value >> 12 & 7);
    public bool Open => (Value & OpenBit) != 0;
    public bool IsEmpty => Type == 0;

    public Block WithOpen(bool open) => new(Type, Facing, open);
}

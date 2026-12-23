using System.Collections.Concurrent;
using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>How air gets from a cell to the next one over.</summary>
public enum BlockPassage : byte
{
    Sealed,
    /// <summary>Through an open door: it joins two rooms without making them one.</summary>
    Doorway,
    Open,
}

/// <summary>Block prototypes turned into <see cref="BlockShape"/>s, each worked out once.</summary>
public sealed class BlockCatalog
{
    private readonly Func<string, BlockPrototype?> _find;
    private readonly ConcurrentDictionary<(string Id, BlockSide Facing, bool Open, ushort Detail), BlockShape> _shapes = new();

    public BlockCatalog(Func<string, BlockPrototype?> find) => _find = find;

    public BlockPrototype? Find(string id) => _find(id);

    /// <summary>An unknown block is there but has no shape and seals nothing.</summary>
    public BlockShape ShapeOf(BlockGrid grid, Block block, ushort detail = 0)
    {
        if (block.IsEmpty) return BlockShape.Nothing;
        return _shapes.GetOrAdd((grid.IdOf(block), block.Facing, block.Open, detail), static (key, find) =>
            find(key.Id) is { } prototype ? BlockShape.Of(prototype, key.Facing, key.Open, new BlockSkin(key.Detail)) : BlockShape.Nothing, _find);
    }

    /// <summary>The block in a cell with everything on it.</summary>
    public BlockShape ShapeAt(BlockGrid grid, BlockCell cell) => ShapeOf(grid, grid[cell], grid.DetailAt(cell));

    public bool HoldsAir(BlockGrid grid, BlockCell cell) => !ShapeOf(grid, grid[cell]).Solid;

    public BlockPassage Passage(BlockGrid grid, BlockCell cell, BlockSide side)
    {
        var here = ShapeAt(grid, cell);
        var there = ShapeAt(grid, cell.Next(side));
        byte bit = side.Bit(), back = side.Opposite().Bit();
        if ((here.Sealed & bit) != 0 || (there.Sealed & back) != 0) return BlockPassage.Sealed;
        return (here.Doorway & bit) != 0 || (there.Doorway & back) != 0 ? BlockPassage.Doorway : BlockPassage.Open;
    }
}

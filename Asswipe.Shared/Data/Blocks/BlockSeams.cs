using System.Numerics;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// The edges plates are welded along. A plate has four, named by the side of the cell they run along, and keeps which of
/// them are done as its detail (<see cref="BlockGrid.DetailAt"/>). Plates that meet at an edge share its seam.
/// </summary>
public static class BlockSeams
{
    public const int Edges = 4;

    /// <summary>One plate at a seam: its cell, the side it sits against, and which of its edges it is.</summary>
    public readonly record struct Edge(BlockCell Cell, BlockSide Facing, BlockSide Along);

    /// <summary>All four edges of a plate.</summary>
    public static ushort All(BlockSide facing) => (ushort)(BlockSides.All & ~(facing.Bit() | facing.Opposite().Bit()));

    /// <summary>Every place a plate can sit that has this edge, the given one first.</summary>
    public static IEnumerable<Edge> Around(BlockCell cell, BlockSide facing, BlockSide along)
    {
        var (ahead, aside) = (cell.Next(facing), cell.Next(along));
        yield return new(cell, facing, along);
        yield return new(cell, along, facing);
        yield return new(aside, facing, along.Opposite());
        yield return new(aside, along.Opposite(), facing);
        yield return new(ahead, facing.Opposite(), along);
        yield return new(ahead, along, facing.Opposite());
        yield return new(ahead.Next(along), facing.Opposite(), along.Opposite());
        yield return new(ahead.Next(along), along.Opposite(), facing.Opposite());
    }

    /// <summary>The edge nearest to a point on one side of a cell.</summary>
    public static BlockSide Nearest(BlockCell cell, BlockSide facing, Vector3 point)
    {
        Vector3 off = point - cell.Center, normal = facing.Normal();
        return BlockSides.Nearest(off - normal * Vector3.Dot(off, normal));
    }
}

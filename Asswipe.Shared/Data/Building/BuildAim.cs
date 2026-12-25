using System.Numerics;
using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Building;

/// <summary>
/// Finds the place on a ship that a line points at. Everything flat lies on the square between two cells, so the line is
/// followed from square to square: to one with something on it that fits, or to an empty one with something next to it to
/// fix a part to. Going on with something, or carrying on a floor or wall in its own plane, comes before starting one that
/// stands off it: looking down past the edge of a floor is about more floor, looking level is about a wall.
/// </summary>
public static class BuildAim
{
    /// <summary>How far (m) behind what the line hits a square can still be meant.</summary>
    public const float Behind = 0.15f;

    /// <summary>A block, or an empty cell to put one in, and the side of the cell it is about.</summary>
    public readonly record struct Spot(BlockCell Cell, BlockSide Side, Vector3 Point)
    {
        /// <summary>The edge of the side nearest to the point.</summary>
        public BlockSide Edge => BlockSeams.Nearest(Cell, Side, Point);
    }

    /// <param name="fits">Whether something can be done there with this block (empty: an empty cell).</param>
    /// <param name="near">Whether a point is in reach.</param>
    public static Spot? Find(BlockGrid grid, BlockCatalog catalog, Vector3 origin, Vector3 direction, float most,
        Func<Spot, string, bool> fits, Func<Vector3, bool> near)
    {
        Vector3 dir = Vector3.Normalize(direction);
        float end = BlockRay.Cast(grid, catalog, origin, dir, most, out float hit, out _, out _) ? MathF.Min(most, hit + Behind) : most;
        var cell = BlockCell.At(origin);
        Span<float> next = stackalloc float[3], per = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            per[i] = dir[i] == 0f ? float.PositiveInfinity : MathF.Abs(1f / dir[i]);
            float low = MathF.Floor(origin[i]);
            next[i] = dir[i] == 0f ? float.PositiveInfinity : (low + (dir[i] > 0f ? 1f : 0f) - origin[i]) / dir[i];
        }
        Spot? corner = null;
        while (true)
        {
            int axis = next[0] <= next[1] && next[0] <= next[2] ? 0 : next[1] <= next[2] ? 1 : 2;
            float t = next[axis];
            if (!(t <= end)) return corner;
            next[axis] += per[axis];
            var side = axis switch
            {
                0 => dir.X > 0f ? BlockSide.East : BlockSide.West,
                1 => dir.Y > 0f ? BlockSide.Up : BlockSide.Down,
                _ => dir.Z > 0f ? BlockSide.South : BlockSide.North,
            };
            var beyond = cell.Next(side);
            Vector3 point = origin + dir * t;
            if (near(point) && On(grid, catalog, cell, side, point, fits) is { } found)
            {
                var spot = new Spot(found.Cell, found.Side, point);
                if (!found.Corner) return spot;
                corner ??= spot;
            }
            cell = beyond;
        }
    }

    /// <summary>What fits on one square, and whether it would only stand off what is next to it.</summary>
    private static (BlockCell Cell, BlockSide Side, bool Corner)? On(BlockGrid grid, BlockCatalog catalog, BlockCell cell, BlockSide side, Vector3 point, Func<Spot, string, bool> fits)
    {
        var (beyond, back) = (cell.Next(side), side.Opposite());
        if (Flat(grid, catalog, cell, side)) return fits(new Spot(cell, side, point), grid.IdOf(grid[cell])) ? (cell, side, false) : null;
        if (Flat(grid, catalog, beyond, back)) return fits(new Spot(beyond, back, point), grid.IdOf(grid[beyond])) ? (beyond, back, false) : null;
        if (Thick(grid, catalog, beyond))
        {
            if (fits(new Spot(beyond, back, point), grid.IdOf(grid[beyond]))) return (beyond, back, false);
            return grid[cell].IsEmpty && fits(new Spot(cell, side, point), string.Empty) ? (cell, side, false) : null; // on it
        }
        if (Thick(grid, catalog, cell)) return null; // from inside it
        if (!Held(grid, catalog, cell, side, out bool here, out bool there)) return null;
        // In line with what it joins, else on the far side, so that a room is built from inside with its walls around it.
        foreach (bool far in here && !there ? new[] { false, true } : [true, false])
        {
            var (at, against) = far ? (beyond, back) : (cell, side);
            if (grid[at].IsEmpty && fits(new Spot(at, against, point), string.Empty)) return (at, against, !here && !there);
        }
        return null;
    }

    /// <summary>Whether a new part against this side of an empty cell would touch something it can be fixed to.</summary>
    public static bool Fixed(BlockGrid grid, BlockCatalog catalog, BlockCell cell, BlockSide side) =>
        grid[cell].IsEmpty && !Covered(grid, catalog, cell, side) && Held(grid, catalog, cell, side, out _, out _);

    /// <summary>Something flat already lies on this square, on either side of it.</summary>
    private static bool Covered(BlockGrid grid, BlockCatalog catalog, BlockCell cell, BlockSide side) =>
        Flat(grid, catalog, cell, side) || Flat(grid, catalog, cell.Next(side), side.Opposite());

    /// <param name="here">Something in the same plane sits on the cell's own side of it.</param>
    /// <param name="there">The same on the other side.</param>
    private static bool Held(BlockGrid grid, BlockCatalog catalog, BlockCell cell, BlockSide side, out bool here, out bool there)
    {
        (here, there) = (false, false);
        bool held = Thick(grid, catalog, cell.Next(side));
        for (int s = 0; s < BlockSides.Count; s++)
        {
            var along = (BlockSide)s;
            if (along == side || along == side.Opposite()) continue;
            var (beside, beyond) = (cell.Next(along), cell.Next(side));
            here |= Flat(grid, catalog, beside, side);
            there |= Flat(grid, catalog, beyond.Next(along), side.Opposite());
            held |= Covered(grid, catalog, cell, along) || Covered(grid, catalog, beyond, along) ||
                Thick(grid, catalog, beside) || Thick(grid, catalog, beyond.Next(along));
        }
        return held | here | there;
    }

    private static bool Thick(BlockGrid grid, BlockCatalog catalog, BlockCell cell) =>
        !grid[cell].IsEmpty && catalog.Find(grid.IdOf(grid[cell])) is { Solid: true } or { Covers: true } or { Mounts: true };

    private static bool Flat(BlockGrid grid, BlockCatalog catalog, BlockCell cell, BlockSide side) =>
        grid[cell] is { IsEmpty: false } block && block.Facing == side && !Thick(grid, catalog, cell);
}

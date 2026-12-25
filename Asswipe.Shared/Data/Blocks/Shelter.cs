namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// Which cells of one grid are shut in, going only by its blocks: nothing gets there from outside but through walls. An open door lets everything in,
/// and the gaps around what isn't welded nothing. Unlike an <see cref="AirMap"/> it holds no air, so everyone can work it out, and only for the cells asked about.
/// </summary>
public sealed class Shelter
{
    private readonly BlockCatalog _catalog;
    private readonly BlockCell _min, _end;
    /// <summary>What is known so far.</summary>
    private readonly Dictionary<BlockCell, bool> _shut = new();

    public BlockGrid Grid { get; }

    /// <summary>Good until a block of the grid changes.</summary>
    public Shelter(BlockGrid grid, BlockCatalog catalog)
    {
        (Grid, _catalog) = (grid, catalog);
        (_min, _end) = grid.Bounds();
    }

    /// <summary>Whether a cell is shut in. In a solid block it goes by the cell on top of that, where the feet of who stands on it are.</summary>
    public bool Shut(BlockCell cell)
    {
        if (Edge(cell) < 0) return false;
        if (!_catalog.HoldsAir(Grid, cell)) cell = cell.Next(BlockSide.Up);
        if (Edge(cell) < 0) return false;
        if (_shut.TryGetValue(cell, out bool known)) return known;

        // To the nearest edge first, so that the open is found in a few steps.
        var reached = new HashSet<BlockCell> { cell };
        var next = new PriorityQueue<BlockCell, int>();
        next.Enqueue(cell, 0);
        bool shut = true;
        while (shut && next.TryDequeue(out var at, out _))
            for (int s = 0; s < BlockSides.Count && shut; s++)
            {
                var side = (BlockSide)s;
                var to = at.Next(side);
                if (reached.Contains(to) || _catalog.Passage(Grid, at, side) is BlockPassage.Sealed or BlockPassage.Leak) continue;
                int edge = Edge(to);
                if (edge < 0 || _shut.TryGetValue(to, out bool there) && !there) { shut = false; break; }
                reached.Add(to);
                next.Enqueue(to, edge);
            }
        foreach (var at in reached) _shut[at] = shut;
        return shut;
    }

    /// <summary>Cells to the nearest side of the box around all blocks. Below 0 outside it.</summary>
    private int Edge(BlockCell c) => Math.Min(Math.Min(Math.Min(c.X - _min.X, _end.X - 1 - c.X), Math.Min(c.Y - _min.Y, _end.Y - 1 - c.Y)), Math.Min(c.Z - _min.Z, _end.Z - 1 - c.Z));
}

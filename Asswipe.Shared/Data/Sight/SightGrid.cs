using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Sight;

/// <summary>
/// Finds what is near an eye without looking at everything: small things in small cells that are only searched close by,
/// larger ones in larger cells, and a short list of what is seen from everywhere. It is filled again every tick. Each level
/// has the size of a cell and how far its things are seen (m).
/// </summary>
public sealed class SightGrid<T>((float Cell, float Range) small, (float Cell, float Range) large)
{
    private readonly record struct Cell(int X, int Y, int Z);
    private readonly record struct Entry(Vector3D<double> At, T Item);

    private sealed class Level(float cell, float range)
    {
        public readonly Dictionary<Cell, List<Entry>> Cells = new();
        public readonly double Size = Math.Max(1.0, cell), Range = range;

        public Cell CellOf(in Vector3D<double> at) => new((int)Math.Floor(at.X / Size), (int)Math.Floor(at.Y / Size), (int)Math.Floor(at.Z / Size));
    }

    private readonly Level _small = new(small.Cell, small.Range), _large = new(large.Cell, large.Range);
    private readonly List<T> _everywhere = [];

    /// <summary>Distances measured since the last <see cref="Clear"/>.</summary>
    public int Checked { get; private set; }

    public void Clear()
    {
        Checked = 0;
        _everywhere.Clear();
        foreach (var level in (Level[])[_small, _large])
        {
            // Cells nobody has been in are let go, so they don't pile up behind something that travels.
            foreach (var (cell, items) in level.Cells) if (items.Count == 0) level.Cells.Remove(cell); else items.Clear();
        }
    }

    public void Add(SightLevel sight, in Vector3D<double> at, T item)
    {
        if (sight == SightLevel.Everywhere || !double.IsFinite(at.X + at.Y + at.Z))
        {
            _everywhere.Add(item);
            return;
        }
        var level = sight == SightLevel.Small ? _small : _large;
        var cell = level.CellOf(at);
        if (!level.Cells.TryGetValue(cell, out var items)) level.Cells[cell] = items = [];
        items.Add(new Entry(at, item));
    }

    /// <summary>Everything that an eye there sees, each thing once.</summary>
    public void Around(in Vector3D<double> eye, Action<T> found)
    {
        foreach (var item in _everywhere) found(item);
        Around(_small, eye, _small.Range, found);
        Around(_large, eye, _large.Range, found);
    }

    /// <summary>The same for an eye that sees small and large things less far than usual.</summary>
    public void Around(in Vector3D<double> eye, double small, double large, Action<T> found)
    {
        foreach (var item in _everywhere) found(item);
        if (small > 0.0) Around(_small, eye, Math.Min(small, _small.Range), found);
        if (large > 0.0) Around(_large, eye, Math.Min(large, _large.Range), found);
    }

    private void Around(Level level, in Vector3D<double> eye, double range, Action<T> found)
    {
        if (level.Cells.Count == 0 || !double.IsFinite(eye.X + eye.Y + eye.Z)) return;
        var reach = new Vector3D<double>(range);
        Cell from = level.CellOf(eye - reach), to = level.CellOf(eye + reach);
        long box = (to.X - from.X + 1L) * (to.Y - from.Y + 1L) * (to.Z - from.Z + 1L);
        if (box > level.Cells.Count)
        {
            // Fewer cells have anything in them than are in reach.
            foreach (var (cell, items) in level.Cells)
                if (cell.X >= from.X && cell.X <= to.X && cell.Y >= from.Y && cell.Y <= to.Y && cell.Z >= from.Z && cell.Z <= to.Z) Look(items, eye, range, found);
            return;
        }
        for (int x = from.X; x <= to.X; x++)
        for (int y = from.Y; y <= to.Y; y++)
        for (int z = from.Z; z <= to.Z; z++)
            if (level.Cells.TryGetValue(new Cell(x, y, z), out var items)) Look(items, eye, range, found);
    }

    private void Look(List<Entry> items, in Vector3D<double> eye, double range, Action<T> found)
    {
        foreach (var entry in items)
        {
            Checked++;
            if ((entry.At - eye).LengthSquared <= range * range) found(entry.Item);
        }
    }
}

namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// The <see cref="BlockPatch"/>es of one grid. After a change only the patches near it are found again, and their heat goes
/// with their blocks. A new block has the temperature things are made at.
/// </summary>
public sealed class PatchMap
{
    private readonly BlockGrid _grid;
    private readonly BlockCatalog _catalog;
    private readonly AirMap _air;
    private readonly double _madeAt, _within;
    private readonly Dictionary<BlockCell, BlockPatch> _patchOf = new();
    private readonly List<BlockPatch> _patches = new();
    private readonly List<PatchLink> _links = new();
    private readonly HashSet<BlockCell> _changed = new();
    private int _nextId = 1;

    /// <param name="madeAt">Degrees Celsius of blocks that are new.</param>
    /// <param name="within">Blocks share a temperature while they are this close (degrees).</param>
    public PatchMap(BlockGrid grid, BlockCatalog catalog, AirMap air, double madeAt, double within)
    {
        (_grid, _catalog, _air, _madeAt, _within) = (grid, catalog, air, madeAt, within);
        air.Rezoned += cells => _changed.UnionWith(cells);
        foreach (var chunk in grid.Chunks)
            for (int y = 0; y < BlockChunk.Size; y++)
            for (int z = 0; z < BlockChunk.Size; z++)
            for (int x = 0; x < BlockChunk.Size; x++)
                if (!chunk[x, y, z].IsEmpty) _changed.Add(new(chunk.Origin.X + x, chunk.Origin.Y + y, chunk.Origin.Z + z));
        Refresh();
    }

    public IReadOnlyList<BlockPatch> Patches => _patches;
    internal IReadOnlyList<PatchLink> Links => _links;
    public BlockPatch? At(BlockCell cell) => _patchOf.GetValueOrDefault(cell);

    /// <summary>Goes up whenever patches were found again.</summary>
    public int Revision { get; private set; }

    /// <summary>Has these patches found again at the next <see cref="Refresh"/>.</summary>
    internal void Reconsider(BlockPatch patch) => _changed.UnionWith(patch.Cells);

    /// <summary>Brings the patches up to date with the blocks and the air. Costs nothing when neither changed.</summary>
    public void Refresh()
    {
        if (_changed.Count == 0) return;
        Revision++;
        var loose = new Dictionary<BlockCell, double>();
        var old = new HashSet<BlockPatch>();
        void Loosen(BlockCell cell)
        {
            if (At(cell) is not { } patch) loose.TryAdd(cell, _madeAt);
            else if (old.Add(patch))
                foreach (var c in patch.Cells) loose[c] = patch.Temperature;
        }
        foreach (var cell in _changed)
        {
            Loosen(cell);
            for (int s = 0; s < BlockSides.Count; s++) Loosen(cell.Next((BlockSide)s));
        }
        _changed.Clear();

        _patches.RemoveAll(old.Contains);
        _links.RemoveAll(l => old.Contains(l.A) || old.Contains(l.B));
        foreach (var patch in old) foreach (var cell in patch.Cells) _patchOf.Remove(cell);

        var keys = loose.Keys.Where(c => !_grid[c].IsEmpty && _catalog.Find(_grid.IdOf(_grid[c])) != null).ToDictionary(c => c, KeyOf);
        var found = new HashSet<BlockPatch>();
        foreach (var start in keys.Keys)
        {
            if (_patchOf.ContainsKey(start)) continue;
            var key = keys[start];
            var cells = new HashSet<BlockCell> { start };
            var next = new Queue<BlockCell>(cells);
            while (next.TryDequeue(out var cell))
                foreach (var side in Along(key))
                {
                    var to = cell.Next(side);
                    if (!keys.TryGetValue(to, out var other) || other != key || Tile(to) != Tile(start) || _patchOf.ContainsKey(to)
                        || Math.Abs(loose[to] - loose[start]) > _within || !cells.Add(to)) continue;
                    next.Enqueue(to);
                }
            var patch = new BlockPatch(_nextId++, key, _catalog.Find(_grid.IdOf(key.Block))!, _catalog.ShapeOf(_grid, key.Block).Sealed != 0, cells, cells.Average(c => loose[c]));
            _patches.Add(patch);
            found.Add(patch);
            foreach (var cell in cells) _patchOf[cell] = patch;
        }
        foreach (var patch in found) Link(patch, found);
    }

    private void Link(BlockPatch patch, HashSet<BlockPatch> found)
    {
        var links = new Dictionary<BlockPatch, PatchLink>();
        var along = Along(patch.Key).ToHashSet();
        foreach (var cell in patch.Cells)
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                if (At(cell.Next(side)) is not { } other || other == patch || found.Contains(other) && other.Id < patch.Id) continue;
                if (!Reaches(patch.Key.Block, side) || !Reaches(other.Key.Block, side.Opposite())) continue;
                if (!links.TryGetValue(other, out var link)) _links.Add(links[other] = link = new PatchLink { A = patch, B = other });
                link.Edges++;
                link.Alike |= other.Key == patch.Key && along.Contains(side) && Tile(cell) == Tile(cell.Next(side));
            }
    }

    private bool Solid(Block block) => _catalog.ShapeOf(_grid, block).Solid;

    /// <summary>A plate touches everything around it except on the side it stands away from.</summary>
    private bool Reaches(Block block, BlockSide side) => Solid(block) || side != block.Facing.Opposite();

    /// <summary>The sides a patch can grow on: never the one that would make it thicker.</summary>
    private IEnumerable<BlockSide> Along(PatchKey key)
    {
        var through = key.Block.Facing;
        if (Solid(key.Block))
        {
            through = BlockSide.Down;
            for (int s = 0; s < BlockSides.Count; s++)
                if (key[(BlockSide)s] != PatchKey.NoAir) { through = (BlockSide)s; break; }
        }
        return Enumerable.Range(0, BlockSides.Count).Select(s => (BlockSide)s).Where(s => s != through && s != through.Opposite());
    }

    private PatchKey KeyOf(BlockCell cell)
    {
        var block = _grid[cell];
        bool solid = Solid(block);
        Span<int> zones = stackalloc int[BlockSides.Count];
        byte covered = 0;
        for (int s = 0; s < BlockSides.Count; s++)
        {
            var side = (BlockSide)s;
            zones[s] = PatchKey.NoAir;
            if (!solid && side == block.Facing.Opposite()) zones[s] = _air.ZoneIdAt(cell); // the air it shares its cell with
            if (!solid && side != block.Facing) continue;
            var next = cell.Next(side);
            if (!_catalog.HoldsAir(_grid, next)) continue;
            zones[s] = _air.ZoneIdAt(next);
            if ((_catalog.ShapeOf(_grid, _grid[next]).Sealed & side.Opposite().Bit()) != 0) covered |= side.Bit();
        }
        // Which way a solid block was put down makes no difference.
        return new PatchKey(solid ? new Block(block.Type, BlockSide.Down) : block, covered, zones[0], zones[1], zones[2], zones[3], zones[4], zones[5]);
    }

    private static (int, int, int) Tile(BlockCell cell)
    {
        static int Of(int at) => (int)Math.Floor(at / (double)AirMap.TileSize);
        return (Of(cell.X), Of(cell.Y), Of(cell.Z));
    }
}

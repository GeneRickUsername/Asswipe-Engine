namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// The air inside one grid, in <see cref="AirZone"/>s. Every cell shut in by sealed sides is in a zone; air passes through
/// sides, never corners. A fixed tiling of the grid keeps zones small, and a doorway always ends one, open or shut. After a
/// change only the zones beside it are made again, and their gas goes with their cells: split by volume, or added together.
/// <see cref="AirFlow"/> moves gas between them. A zone with a hole stays one until its air is the same as outside's.
/// </summary>
public sealed class AirMap
{
    /// <summary>The id of everywhere that isn't in a zone.</summary>
    public const int Outside = 0;

    /// <summary>Most metres of cells that merge into one zone, on each axis.</summary>
    public const int TileSize = 5;

    private readonly BlockGrid _grid;
    private readonly BlockCatalog _catalog;
    private readonly Dictionary<BlockCell, int> _zoneOf = new();
    private readonly Dictionary<int, AirZone> _zones = new();
    private readonly List<AirOpening> _openings = new();
    private int _nextId = 1;

    private List<Room>? _rooms;

    public IReadOnlyCollection<AirZone> Zones => _zones.Values;
    public IReadOnlyList<AirOpening> Openings => _openings;

    /// <summary>Goes up whenever a cell may have come to be in another zone, in none, or in a solid block.</summary>
    public int Revision { get; private set; }

    /// <summary>Finds everything that is sealed. <paramref name="fill"/> gives the gas for a volume (m^3).</summary>
    public AirMap(BlockGrid grid, BlockCatalog catalog, Func<double, GasMix> fill)
    {
        _grid = grid;
        _catalog = catalog;
        var seen = new HashSet<BlockCell>();
        var (min, end) = grid.Bounds();
        for (int y = min.Y; y < end.Y; y++)
        for (int z = min.Z; z < end.Z; z++)
        for (int x = min.X; x < end.X; x++)
        {
            var cell = new BlockCell(x, y, z);
            if (seen.Contains(cell) || !_catalog.HoldsAir(grid, cell)) continue;
            var region = Spread(cell, null, out bool escaped, stopOutside: false);
            seen.UnionWith(region);
            if (escaped) continue;
            foreach (var piece in Pieces(region)) Add(piece, fill(piece.Count));
        }
        FindOpenings(_zones.Keys.ToHashSet());
    }

    /// <summary>Raised with every cell that may have come to be in another zone, in none, or in a solid block.</summary>
    public event Action<IReadOnlyCollection<BlockCell>>? Rezoned;

    public AirZone? Find(int id) => _zones.GetValueOrDefault(id);
    public int ZoneIdAt(BlockCell cell) => _zoneOf.GetValueOrDefault(cell);
    public AirZone? ZoneAt(BlockCell cell) => Find(ZoneIdAt(cell));

    /// <summary>The zones grouped into rooms.</summary>
    public IReadOnlyList<Room> Rooms => _rooms ??= FindRooms();
    public Room? RoomAt(BlockCell cell) => ZoneAt(cell) is { } zone ? Rooms.First(r => r.Zones.Contains(zone)) : null;

    /// <summary>
    /// Call after a cell changed. <paramref name="before"/> is what it held; <paramref name="outside"/> gives the outside
    /// gas for a volume, for space that was outside and is now closed in.
    /// </summary>
    public void Changed(BlockCell cell, Block before, Func<double, GasMix> outside)
    {
        Revision++;
        bool wasSolid = _catalog.ShapeOf(_grid, before).Solid;
        bool holdsAir = _catalog.HoldsAir(_grid, cell);

        var beside = new List<BlockCell> { cell };
        for (int s = 0; s < BlockSides.Count; s++) beside.Add(cell.Next((BlockSide)s));
        var touched = beside.Select(ZoneIdAt).Where(id => id != Outside).ToHashSet();

        // Outside cells that can't get out any more are closed in.
        var closedIn = new HashSet<BlockCell>();
        foreach (var seed in beside)
        {
            if (ZoneIdAt(seed) != Outside || closedIn.Contains(seed) || !_catalog.HoldsAir(_grid, seed)) continue;
            var region = Spread(seed, null, out bool escaped, stopOutside: true);
            if (escaped) continue;
            foreach (var c in region)
                if (ZoneIdAt(c) is var id && id != Outside) touched.Add(id);
                else closedIn.Add(c);
        }

        // The space a solid block leaves in a wall belongs to the inside, and leaks through its outer side.
        if (wasSolid && holdsAir && Enumerable.Range(0, BlockSides.Count).Select(s => (BlockSide)s)
                .Any(s => ZoneIdAt(cell.Next(s)) != Outside && _catalog.Passage(_grid, cell, s) == BlockPassage.Open))
            closedIn.Add(cell);
        if (touched.Count == 0 && closedIn.Count == 0)
        {
            Rezoned?.Invoke([cell]);
            return;
        }

        var old = touched.Select(id => _zones[id]).ToList();
        var loose = new HashSet<BlockCell>(closedIn);
        foreach (var zone in old) loose.UnionWith(zone.Cells);
        Rezoned?.Invoke(loose.Append(cell).ToHashSet());
        if (!holdsAir) loose.Remove(cell);
        var near = LinkedTo(touched);
        var leftOf = old.ToDictionary(r => r.Id, r => r.Cells.Count(loose.Contains));

        var pieces = new List<(HashSet<BlockCell> Cells, GasMix Gas, Dictionary<int, int> From)>();
        foreach (var piece in Pieces(loose))
        {
            // Space a solid block just left has no gas of its own: what is there spreads into it.
            int fresh = piece.Count(c => closedIn.Contains(c) && !(wasSolid && c == cell));
            var gas = outside(fresh);
            var from = piece.Select(ZoneIdAt).Where(id => id != Outside).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (id, count) in from) gas.Add(_zones[id].Gas, (double)count / leftOf[id]);
            pieces.Add((piece, gas, from));
        }

        foreach (var zone in old) Drop(zone);
        var changed = new HashSet<int>();
        // The biggest piece of an old zone keeps its id.
        foreach (var (cells, gas, from) in pieces.OrderByDescending(p => p.Cells.Count))
        {
            int keep = from.OrderByDescending(f => f.Value).Select(f => f.Key).FirstOrDefault(id => !_zones.ContainsKey(id));
            var zone = Add(cells, gas, keep);
            foreach (int id in from.Keys) zone.Reacting.Lit.UnionWith(old.First(z => z.Id == id).Reacting.Lit); // what burns keeps burning
            changed.Add(zone.Id);
        }
        FindOpenings(changed.Concat(near).Where(_zones.ContainsKey).ToHashSet());
    }

    /// <summary>Call after the air outside changed, so that what had become equal to it flows again.</summary>
    public void OutsideChanged()
    {
        foreach (var opening in _openings) if (opening.B == Outside) opening.EqualAt = (-1, -1);
    }

    /// <summary>Gives a zone back to outside: its hole has let the difference out.</summary>
    internal void Dissolve(AirZone zone)
    {
        Revision++;
        var near = LinkedTo(new HashSet<int> { zone.Id });
        Drop(zone);
        near.Remove(zone.Id);
        Rezoned?.Invoke(zone.Cells);
        FindOpenings(near);
    }

    private AirZone Add(HashSet<BlockCell> cells, GasMix gas, int id = Outside)
    {
        var zone = new AirZone(id != Outside ? id : _nextId++, cells, gas);
        _zones[zone.Id] = zone;
        foreach (var cell in cells) _zoneOf[cell] = zone.Id;
        return zone;
    }

    private void Drop(AirZone zone)
    {
        _rooms = null;
        _zones.Remove(zone.Id);
        foreach (var cell in zone.Cells) _zoneOf.Remove(cell);
        _openings.RemoveAll(o => o.A == zone.Id || o.B == zone.Id);
    }

    private HashSet<int> LinkedTo(IReadOnlySet<int> ids) =>
        _openings.Where(o => ids.Contains(o.A) || ids.Contains(o.B)).SelectMany(o => new[] { o.A, o.B }).Where(id => id != Outside).ToHashSet();

    /// <summary>Cells cut up into what will be zones: one tile, no sealed side or door in the way. A cell on its own goes with one beside it, or it would hold up all the air that passes.</summary>
    private List<HashSet<BlockCell>> Pieces(HashSet<BlockCell> cells)
    {
        var pieces = new List<HashSet<BlockCell>>();
        foreach (var tile in cells.GroupBy(c => (Tile(c.X), Tile(c.Y), Tile(c.Z))).Select(g => g.ToHashSet()).ToList())
            while (tile.Count > 0)
            {
                var piece = Spread(tile.First(), tile, out _, stopOutside: false);
                tile.ExceptWith(piece);
                pieces.Add(piece);
            }
        foreach (var lone in pieces.Where(p => p.Count == 1).ToList())
        {
            var cell = lone.First();
            var beside = Enumerable.Range(0, BlockSides.Count).Select(s => (BlockSide)s).Where(s => _catalog.Passage(_grid, cell, s) == BlockPassage.Open)
                .Select(s => pieces.Find(p => p != lone && p.Contains(cell.Next(s)))).FirstOrDefault(p => p != null);
            if (beside == null) continue;
            beside.Add(cell);
            pieces.Remove(lone);
        }
        return pieces;

        static int Tile(int at) => (int)Math.Floor(at / (double)TileSize);
    }

    private List<Room> FindRooms()
    {
        var joined = _openings.Where(o => o.B != Outside && !o.Doorway).SelectMany(o => new[] { (o.A, o.B), (A: o.B, B: o.A) }).ToLookup(o => o.A, o => o.B);
        var left = _zones.Keys.ToHashSet();
        var rooms = new List<Room>();
        foreach (int first in _zones.Keys)
        {
            if (!left.Remove(first)) continue;
            var found = new List<int> { first };
            for (int i = 0; i < found.Count; i++) found.AddRange(joined[found[i]].Where(left.Remove));
            rooms.Add(new Room(found.Select(id => _zones[id]).ToList()));
        }
        return rooms;
    }

    /// <summary>
    /// Every cell air reaches from <paramref name="start"/>. <paramref name="within"/> keeps it to those cells. It has
    /// escaped once it is past everything built; with <paramref name="stopOutside"/> it heads for the nearest edge and stops
    /// there, so asking "is this still outside?" in open space takes a few steps.
    /// </summary>
    private HashSet<BlockCell> Spread(BlockCell start, HashSet<BlockCell>? within, out bool escaped, bool stopOutside)
    {
        var (min, end) = _grid.Bounds();
        int ToEdge(BlockCell c) => Math.Min(Math.Min(Math.Min(c.X - min.X, end.X - 1 - c.X), Math.Min(c.Y - min.Y, end.Y - 1 - c.Y)), Math.Min(c.Z - min.Z, end.Z - 1 - c.Z));

        escaped = false;
        var reached = new HashSet<BlockCell> { start };
        if (within == null && ToEdge(start) < 0) { escaped = true; return reached; }
        var next = new PriorityQueue<BlockCell, int>();
        next.Enqueue(start, 0);
        while (next.TryDequeue(out var cell, out _))
        {
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                var to = cell.Next(side);
                if (reached.Contains(to) || within?.Contains(to) == false || _catalog.Passage(_grid, cell, side) != BlockPassage.Open) continue;
                if (within == null && ToEdge(to) < 0)
                {
                    escaped = true;
                    if (stopOutside) return reached;
                    continue;
                }
                reached.Add(to);
                next.Enqueue(to, stopOutside ? ToEdge(to) : 0);
            }
        }
        return reached;
    }

    /// <summary>Measures again every opening these zones have.</summary>
    private void FindOpenings(IReadOnlySet<int> ids)
    {
        _rooms = null;
        _openings.RemoveAll(o => ids.Contains(o.A) || ids.Contains(o.B));
        var found = new Dictionary<(int A, int B), AirOpening>();
        var sides = new Dictionary<AirOpening, int>();
        foreach (int id in ids)
        {
            var zone = _zones[id];
            zone.Holed = false;
            foreach (var cell in zone.Cells)
                for (int s = 0; s < BlockSides.Count; s++)
                {
                    int other = ZoneIdAt(cell.Next((BlockSide)s));
                    if (other == id) continue;
                    var passage = _catalog.Passage(_grid, cell, (BlockSide)s);
                    if (passage == BlockPassage.Sealed) continue;
                    if (other == Outside && passage != BlockPassage.Doorway) zone.Holed = true;
                    if (ids.Contains(other) && other < id) continue; // counted from the other side
                    if (!found.TryGetValue((id, other), out var opening)) _openings.Add(found[(id, other)] = opening = new AirOpening(id, other));
                    opening.Area += passage == BlockPassage.Leak ? _catalog.LeakArea(_grid, cell, (BlockSide)s) : 1.0;
                    if (passage == BlockPassage.Open) opening.Doorway = false;
                    var through = cell.Next((BlockSide)s).Center - cell.Center;
                    opening.Middle += cell.Center + through * 0.5f;
                    opening.Way += through;
                    sides[opening] = sides.GetValueOrDefault(opening) + 1;
                }
        }
        foreach (var (opening, count) in sides)
        {
            opening.Middle /= count;
            opening.Way = opening.Way.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize(opening.Way) : System.Numerics.Vector3.UnitX;
        }
    }
}

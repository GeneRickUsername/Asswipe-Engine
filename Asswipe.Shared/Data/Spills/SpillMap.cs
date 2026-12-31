using Asswipe.Shared.Data.Atmosphere;
using System.Numerics;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;

namespace Asswipe.Shared.Data.Spills;

/// <summary>
/// Everything spilled in one grid, or in the open world, in <see cref="SpillPatch"/>es of 1 m cells. Liquid falls first, then
/// covers the floor with a film, then flows to lower neighbors, then rises into the cell above. Powder piles up instead
/// (<see cref="PowderSlide"/>). Nothing is lost on the way.
/// </summary>
public sealed class SpillMap
{
    public const double LitresPerCell = 1000.0;
    /// <summary>Fewer litres than this are as good as none.</summary>
    public const double Least = 1e-6;
    private static readonly CardinalSide[] Around = [CardinalSide.West, CardinalSide.East, CardinalSide.North, CardinalSide.South];

    private readonly SubstanceCatalog _substances;
    private readonly Func<string, FluidPrototype?> _kinds;
    private readonly Dictionary<SpillCell, List<SpillPatch>> _cells = new();
    private readonly Dictionary<int, SpillPatch> _patches = new();
    private readonly List<int> _gone = new();
    private readonly List<SpillFlow> _flows = new();
    private readonly PowderSlide _slide;
    private int _nextId = 1;

    public SpillMap(ISpillGround ground, SubstanceCatalog substances, SpillRulesPrototype rules, Func<string, FluidPrototype?> kinds)
    {
        (Ground, _substances, Rules, _kinds) = (ground, substances, rules, kinds);
        _slide = new PowderSlide(this);
    }

    public ISpillGround Ground { get; }
    public SpillRulesPrototype Rules { get; }
    public IReadOnlyCollection<SpillPatch> Patches => _patches.Values;
    public IReadOnlyList<SpillPatch> At(SpillCell cell) => _cells.TryGetValue(cell, out var list) ? list : [];
    public double Total => _patches.Values.Sum(p => p.Holds.Total);
    /// <summary>Litres that fell out of the map.</summary>
    public double Lost { get; private set; }

    // ------------------------------------------------------------------ what a patch is like

    public bool IsLiquid(string id) => _substances.StateOf(id) == SubstanceState.Liquid;

    public double Liquid(SpillPatch patch)
    {
        double sum = 0.0;
        foreach (var (id, litres) in patch.Holds.Litres) if (IsLiquid(id)) sum += litres;
        return sum;
    }

    /// <summary>Litres in it that are not liquid.</summary>
    public double Powder(SpillPatch patch) => patch.Holds.Total - Liquid(patch);

    /// <summary>Litres of powder in it that would fall off a wall.</summary>
    private double Loose(SpillPatch patch)
    {
        double sum = 0.0;
        foreach (var (id, litres) in patch.Holds.Litres) if (!IsLiquid(id) && _kinds(id)?.Sticks != true) sum += litres;
        return sum;
    }

    /// <summary>Litres of all that is in it that lie on a square metre.</summary>
    public double Thickness(SpillPatch patch)
    {
        double all = 0.0, film = 0.0;
        foreach (var (id, litres) in patch.Holds.Litres)
        {
            all += litres;
            film += litres * (_kinds(id)?.FilmThickness ?? new FluidPrototype().FilmThickness);
        }
        return all > 0.0 ? film / all * LitresPerCell : 0.0;
    }

    /// <summary>Litres of its liquids that a square metre of floor holds as a film.</summary>
    public double Film(SpillPatch patch)
    {
        double liquid = 0.0, film = 0.0;
        foreach (var (id, litres) in patch.Holds.Litres)
        {
            if (!IsLiquid(id)) continue;
            liquid += litres;
            film += litres * (_kinds(id)?.FilmThickness ?? new FluidPrototype().FilmThickness);
        }
        return liquid > 0.0 ? film / liquid * LitresPerCell : 0.0;
    }

    public bool Lies(SpillPatch patch) => patch.Normal.Y >= Rules.FloorAt;

    private double Holds(SpillPatch patch) => patch.Afloat ? 0.0 : Film(patch) * (Lies(patch) ? 1.0 : patch.Normal.Y <= -Rules.FloorAt ? Rules.CeilingHolds : Rules.WallHolds);

    /// <summary>What lies on the floor of a cell, or on the full cell below.</summary>
    internal SpillPatch? Lying(SpillCell cell)
    {
        SpillPatch? lowest = null;
        foreach (var p in At(cell)) if (Lies(p) && (lowest == null || p.At.Y < lowest.At.Y)) lowest = p;
        return lowest;
    }

    /// <summary>Litres that still fit over a patch in its cell.</summary>
    internal static double Free(SpillPatch patch) => (1.0 - patch.At.Y) * LitresPerCell - patch.Holds.Total;

    private bool Full(SpillCell cell) => Lying(cell) is { } p && Free(p) <= Rules.Settled;

    /// <summary>What liquid in a cell rests on (0..1 m): its floor, or the liquid that fills the cell below. Null: nothing.</summary>
    private float? Support(SpillCell cell) => Ground.Floor(cell) ?? (Full(cell.Next(CardinalSide.Down)) ? 0f : null);

    /// <summary>The liquid that rests on this one.</summary>
    internal SpillPatch? OnTop(SpillPatch patch) =>
        Ground.Open(patch.Cell, CardinalSide.Up) && Lying(patch.Cell.Next(CardinalSide.Up)) is { Afloat: true } above ? above : null;

    /// <summary>How high the liquid stands there, counting what rests on top of it (m).</summary>
    public double Level(SpillPatch patch)
    {
        while (OnTop(patch) is { } above) patch = above;
        return patch.Cell.Y + patch.At.Y + patch.Holds.Total / LitresPerCell;
    }

    /// <summary>The heap of powder a point is in, or null.</summary>
    public SpillPatch? Heap(Vector3 point) =>
        Lying(SpillCell.At(point)) is { } p && p.Cell.Y + p.At.Y <= point.Y && p.Cell.Y + p.At.Y + Powder(p) / LitresPerCell >= point.Y ? p : null;

    /// <summary>What a point is under, or null when it is not under liquid.</summary>
    public SpillPatch? Over(Vector3 point) => Lying(SpillCell.At(point)) is { } p && Liquid(p) > 0.0 && Level(p) > point.Y ? p : null;

    // ------------------------------------------------------------------ adding and taking

    /// <summary>Puts something on a surface. <paramref name="at"/> is from the cell's corner.</summary>
    public SpillPatch? Add(SpillCell cell, Vector3 at, Vector3 normal, GasMix litres) => Put(cell, at, normal, litres, afloat: false);

    private SpillPatch? Put(SpillCell cell, Vector3 at, Vector3 normal, GasMix litres, bool afloat)
    {
        if (litres.Total <= 0.0) return null;
        at = Vector3.Clamp(at, Vector3.Zero, Vector3.One);
        if (!_cells.TryGetValue(cell, out var list)) _cells[cell] = list = new();
        float alike = MathF.Cos(Rules.MergeAngle * MathF.PI / 180f);
        var into = list.Find(p => Vector3.Dot(p.Normal, normal) >= alike && MathF.Abs(Vector3.Dot(p.At - at, normal)) <= Rules.MergeDistance);
        if (into == null)
        {
            into = new SpillPatch(_nextId++, cell, at, normal, new GasMix(_substances, litres.Temperature), afloat);
            list.Add(into);
            _patches[into.Id] = into;
        }
        else into.At = Vector3.Lerp(into.At, at with { Y = Lies(into) ? into.At.Y : at.Y }, (float)(litres.Total / (into.Holds.Total + litres.Total)));
        into.Holds.Add(litres);
        Wake(cell);
        return into;
    }

    /// <summary>Lets something fall in a cell until a floor or liquid stops it. Null: it fell out of the map.</summary>
    public SpillPatch? Drop(SpillCell cell, Vector3 at, GasMix litres)
    {
        for (int fallen = 0; fallen <= Rules.MostFall; fallen++, cell = cell.Next(CardinalSide.Down))
            if (Support(cell) is { } floor) return Put(cell, at with { Y = floor }, Vector3.UnitY, litres, afloat: Ground.Floor(cell) == null);
        Lost += litres.Total;
        return null;
    }

    /// <summary>Call after a patch's contents changed.</summary>
    public void Touch(SpillPatch patch)
    {
        Wake(patch.Cell);
        if (patch.Holds.Total <= Least) Remove(patch);
    }

    private void Remove(SpillPatch patch)
    {
        if (!_patches.Remove(patch.Id)) return;
        _gone.Add(patch.Id);
        _cells[patch.Cell].Remove(patch);
        if (_cells[patch.Cell].Count == 0) _cells.Remove(patch.Cell);
    }

    private void Wake(SpillCell cell)
    {
        foreach (var p in At(cell)) p.Awake = true;
        for (int s = 0; s < CardinalSides.Count; s++) foreach (var p in At(cell.Next((CardinalSide)s))) p.Awake = true;
    }

    /// <summary>Call after the ground changed: what lost its surface falls, and a new block pushes liquid out.</summary>
    public void Changed(SpillCell cell)
    {
        var loose = At(cell).ToList();
        for (int s = 0; s < CardinalSides.Count; s++) loose.AddRange(At(cell.Next((CardinalSide)s)));
        Wake(cell);
        foreach (var patch in loose)
        {
            bool buried = Ground.Floor(patch.Cell) != null && Enumerable.Range(0, CardinalSides.Count).All(s => !Ground.Open(patch.Cell, (CardinalSide)s));
            if (!buried && (patch.Afloat || !Ground.Open(patch.Cell, patch.Against))) continue;
            Remove(patch);
            var to = buried ? Beside(patch.Cell) : patch.Cell;
            Drop(to, patch.At, patch.Holds);
        }

        // Out of a closed cell it goes to one that still has room, up if there is none at the side.
        SpillCell Beside(SpillCell from)
        {
            foreach (var side in Around.Append(CardinalSide.Up).Append(CardinalSide.Down))
                if (Enumerable.Range(0, CardinalSides.Count).Any(s => Ground.Open(from.Next(side), (CardinalSide)s))) return from.Next(side);
            return from;
        }
    }

    // ------------------------------------------------------------------ flowing

    /// <summary>One step of flowing. Returns whether anything moved.</summary>
    public bool Step()
    {
        _flows.Clear();
        var awake = _patches.Values.Where(p => p.Awake).ToList();
        foreach (var patch in awake)
        {
            patch.Awake = false;
            if (!Lies(patch)) continue;
            Plan(patch);
            _slide.Plan(patch, _flows);
        }
        bool moved = false;
        foreach (var (from, to, litres, powder) in _flows)
        {
            var taken = powder ? TakePowder(from, litres) : TakeLiquid(from, litres);
            Wake(from.Cell);
            Vector3 toward = to.Center - from.Cell.Center; // it comes in over the side they share
            Drop(to, new Vector3(0.5f, 0f, 0.5f) - toward * 0.3f, taken);
            moved = true;
        }
        foreach (var patch in awake)
        {
            if (!_patches.ContainsKey(patch.Id)) continue;
            moved |= Lies(patch) ? _slide.Sink(patch) | Rise(patch) : RunDown(patch);
            if (patch.Holds.Total <= Least) Remove(patch);
        }
        return moved;
    }

    private void Plan(SpillPatch patch)
    {
        double spare = Liquid(patch) - Holds(patch);
        if (spare <= Least) return;
        if (patch.Afloat && Ground.Floor(patch.Cell) == null && Lying(patch.Cell.Next(CardinalSide.Down)) is var below)
        {
            // Down first: into what the cell below has room for.
            double room = below == null ? LitresPerCell : Free(below);
            if (room > Rules.Settled)
            {
                _flows.Add(new SpillFlow(patch, patch.Cell.Next(CardinalSide.Down), Math.Min(room, spare), Powder: false));
                patch.Awake = true;
                return;
            }
        }
        double level = Level(patch), all = 0.0;
        bool covered = OnTop(patch) != null;
        int first = _flows.Count;
        foreach (var side in Around)
        {
            if (!Ground.Open(patch.Cell, side)) continue;
            var to = patch.Cell.Next(side);
            if (covered && Full(to)) continue; // what is on top evens out by itself
            double there = Support(to) is not { } floor ? to.Y - 1.0 : Lying(to) is { } other ? Level(other) : to.Y + floor;
            double wants = (level - there) * LitresPerCell;
            if (wants <= Rules.Settled) continue;
            wants *= Rules.Spread;
            _flows.Add(new SpillFlow(patch, to, wants, Powder: false));
            all += wants;
        }
        if (all <= spare) return;
        for (int i = first; i < _flows.Count; i++) _flows[i] = _flows[i] with { Litres = _flows[i].Litres * spare / all };
    }

    /// <summary>What a cell has no room for goes into the one above.</summary>
    private bool Rise(SpillPatch patch)
    {
        double over = -Free(patch);
        if (over <= Rules.Settled || !Ground.Open(patch.Cell, CardinalSide.Up)) return false;
        var up = patch.Cell.Next(CardinalSide.Up);
        var rising = TakeLiquid(patch, over);
        if (over - rising.Total > Least) rising.Add(TakePowder(patch, over - rising.Total));
        Put(up, patch.At with { Y = Ground.Floor(up) ?? 0f }, Vector3.UnitY, rising, afloat: Ground.Floor(up) == null);
        return true;
    }

    /// <summary>What a wall or a ceiling can't hold: most liquid, and all powder that doesn't stick.</summary>
    private bool RunDown(SpillPatch patch)
    {
        double over = Liquid(patch) - Holds(patch);
        bool moved = false;
        if (over > Least) { Drop(patch.Cell, patch.At, TakeLiquid(patch, over)); moved = true; }
        if (Loose(patch) > Least) { Drop(patch.Cell, patch.At, Take(patch, id => !IsLiquid(id) && _kinds(id)?.Sticks != true, 1.0)); moved = true; }
        return moved;
    }

    /// <summary>Takes litres of liquid out, of each kind in proportion. Powder stays.</summary>
    public GasMix TakeLiquid(SpillPatch patch, double litres) => Take(patch, IsLiquid, Share(litres, Liquid(patch)));

    /// <summary>Takes litres of powder out, of each kind in proportion. Liquid stays.</summary>
    public GasMix TakePowder(SpillPatch patch, double litres) => Take(patch, id => !IsLiquid(id), Share(litres, Powder(patch)));

    private static double Share(double litres, double all) => all > 0.0 ? Math.Min(1.0, litres / all) : 0.0;

    private GasMix Take(SpillPatch patch, Func<string, bool> which, double share)
    {
        var taken = new GasMix(_substances, patch.Holds.Temperature);
        foreach (string id in patch.Holds.Litres.Keys.Where(which).ToArray())
            taken.Add(id, -patch.Holds.Add(id, share >= 1.0 ? double.NegativeInfinity : -patch.Holds[id] * share));
        return taken;
    }

    // ------------------------------------------------------------------ telling clients

    /// <summary>What changed enough since the last call, and the ids of patches that are gone.</summary>
    public (List<SpillPatch> Changed, List<int> Gone) TakeChanges()
    {
        var changed = new List<SpillPatch>();
        foreach (var p in _patches.Values)
        {
            double now = p.Holds.Total;
            double enough = Rules.TellShare * Math.Max(now, p.Told.Litres);
            if (Powder(p) > Least) enough = Math.Min(enough, Rules.TellPowder); // someone may stand on it
            if (p.Told.Kinds == p.Holds.KindsVersion && Math.Abs(now - p.Told.Litres) <= enough) continue;
            p.Told = (now, p.Holds.KindsVersion);
            changed.Add(p);
        }
        var gone = _gone.ToList();
        _gone.Clear();
        return (changed, gone);
    }
}

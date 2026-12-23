using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>
/// The nets of one <see cref="PipeGrid"/> and what is in them. After a change only the nets it touches are found again, and
/// what they held is split by volume or added together. <see cref="PipeFlow"/> moves things in and out.
/// </summary>
public sealed class PipeMap
{
    /// <summary>Where a net meets the outside: a vent, or an end that broke.</summary>
    internal sealed class Opening
    {
        public required PipePart Part;
        public required BlockSide Side;
        /// <summary>A vent lets only gas through.</summary>
        public required bool Vent;
        /// <summary>It is closed while its part is off: a vent, or the broken front of a device.</summary>
        public required bool Switched;
        /// <summary>The gas on both sides (<see cref="GasMix.Version"/>) when they were last found equal.</summary>
        public (int Net, int Room) EqualAt = (-1, -1);
    }

    /// <summary>All the m^2 of a net in one zone, outside (<see cref="AirMap.Outside"/>), or inside one patch of solid blocks.</summary>
    internal readonly record struct Surface(PipeNet Net, int Zone, BlockPatch? Inside, double Area);

    private readonly PipeGrid _grid;
    private readonly Func<string, PipePartPrototype?> _find;
    private readonly Dictionary<PipePart, PipeNet> _netOf = new();
    private readonly List<PipeNet> _nets = new();
    private readonly List<PipePart> _devices = new();
    private readonly List<Opening> _openings = new();
    private readonly List<PipePart> _plates = new();
    private List<HeatPower.Pair> _pairs = new();
    private int _nextId = 1;

    private readonly SubstanceCatalog _substances;
    private (int Air, int Patches, List<Surface> Found) _surfaces = (-1, -1, []);
    private readonly Dictionary<PipeNet, (PipePart Part, double Holds)> _weakest = new();

    public PipeMap(PipeGrid grid, Func<string, PipePartPrototype?> find, SubstanceCatalog substances)
    {
        _substances = substances;
        _grid = grid;
        _find = find;
        Changed(grid.Parts, null);
    }

    public IReadOnlyList<PipeNet> Nets => _nets;
    public PipeNet? NetOf(PipePart? part) => part == null ? null : _netOf.GetValueOrDefault(part);
    internal IReadOnlyList<PipePart> Devices => _devices;
    internal IReadOnlyList<Opening> Openings => _openings;
    /// <summary>The generator plates that touch.</summary>
    internal IReadOnlyList<HeatPower.Pair> Plates => _pairs;
    internal PipePartPrototype? Kind(PipePart part) => _find(part.Part);

    /// <summary>The net in front of a device. The device itself counts to the one behind it.</summary>
    public PipeNet? Ahead(PipePart device) => NetOf(_grid.Joined(device, device.Facing));

    /// <summary>
    /// Call after parts were added, taken or joined, with every part whose ends changed. Switching a device changes no net.
    /// Returns what was inside a part that was taken away.
    /// </summary>
    public (GasMix Gas, GasMix Others) Changed(IEnumerable<PipePart> parts, PipePart? removed)
    {
        var loose = new HashSet<PipePart>();
        var old = new HashSet<PipeNet>();
        void Loosen(PipePart part)
        {
            if (NetOf(part) is not { } net) loose.Add(part);
            else if (old.Add(net)) loose.UnionWith(net.Parts);
        }
        foreach (var part in parts)
        {
            Loosen(part);
            // An end that met this part may have been counted as broken.
            for (int s = 0; s < BlockSides.Count; s++)
                if (_grid.Joined(part, (BlockSide)s) is { } next) Loosen(next);
        }
        GasMix gasOut = new(_substances), restOut = new(_substances);
        if (removed != null)
        {
            Loosen(removed);
            if (NetOf(removed) is { } net)
            {
                gasOut.Add(net.Gas, VolumeOf(removed) / net.Volume);
                restOut.Add(net.Rest, VolumeOf(removed) / net.Volume);
            }
            loose.Remove(removed);
        }

        var pieces = Pieces(loose).Select(piece =>
        {
            var from = piece.Where(_netOf.ContainsKey).GroupBy(p => _netOf[p]).Select(g => (Net: g.Key, Share: g.Sum(VolumeOf) / g.Key.Volume)).ToList();
            return (Parts: piece, From: from);
        }).ToList();

        foreach (var net in old)
        {
            _nets.Remove(net);
            _weakest.Remove(net);
            foreach (var part in net.Parts) _netOf.Remove(part);
        }
        foreach (var (piece, from) in pieces.OrderByDescending(p => p.Parts.Count))
        {
            // The biggest piece of an old net keeps its id.
            var most = from.OrderByDescending(f => f.Share * f.Net.Volume).Select(f => f.Net).FirstOrDefault();
            int id = most != null && _nets.All(n => n.Id != most.Id) ? most.Id : _nextId++;
            var net = new PipeNet(id, piece, piece.Sum(VolumeOf), _substances);
            foreach (var (was, share) in from)
            {
                net.Gas.Add(was.Gas, share);
                net.Rest.Add(was.Rest, share);
                net.Reacting.Lit.UnionWith(was.Reacting.Lit);
            }
            net.EvenOut();
            _nets.Add(net);
            var weakest = piece.OrderBy(p => (p.X, p.Y, p.Z)).MinBy(HoldsOf)!;
            _weakest[net] = (weakest, HoldsOf(weakest));
            foreach (var part in piece) _netOf[part] = net;
        }

        if (removed != null) loose.Add(removed);
        FindWork(loose);
        _pairs = HeatPower.Touching(_grid, _plates, p => Kind(p) is { Passes: > 0f }).ToList();
        _surfaces.Air = -1;
        return (gasOut, restOut);
    }

    /// <summary>The net a radiator or heater works on: what has come through it, or without anything there its own.</summary>
    internal PipeNet? Worked(PipePart part) => Ahead(part) ?? NetOf(part);

    /// <summary>Where nets trade heat. Found again only after pipes or rooms changed. </summary>
    internal IReadOnlyList<Surface> Surfaces(BlockGrid blocks, BlockCatalog catalog, AirMap air, PatchMap? patches)
    {
        if (_surfaces.Air == air.Revision && _surfaces.Patches == (patches?.Revision ?? 0)) return _surfaces.Found;
        var areas = new Dictionary<(PipeNet Net, int Zone, BlockPatch? Inside), double>();
        foreach (var (part, own) in _netOf)
        {
            if (Kind(part) is not { Surface: > 0.0 and var area } kind) continue;
            int zone = air.ZoneIdAt(part.Cell);
            var inside = catalog.HoldsAir(blocks, part.Cell) ? null : patches?.At(part.Cell);
            if (zone == AirMap.Outside && inside == null && !catalog.HoldsAir(blocks, part.Cell)) continue;
            var key = (kind.Device == PipeDevice.Through ? Worked(part)! : own, zone, inside);
            areas[key] = areas.GetValueOrDefault(key) + area;
        }
        _surfaces = (air.Revision, patches?.Revision ?? 0, areas.Select(a => new Surface(a.Key.Net, a.Key.Zone, a.Key.Inside, a.Value)).ToList());
        return _surfaces.Found;
    }

    /// <summary>The part of a net that bursts first, and the kPa it holds.</summary>
    internal (PipePart Part, double Holds)? Weakest(PipeNet net) => _weakest.TryGetValue(net, out var weakest) ? weakest : null;

    private double HoldsOf(PipePart part) => Kind(part)?.MostInside ?? 0.0;

    internal double VolumeOf(PipePart part) => Math.Max(0.001, Kind(part)?.Volume ?? 0.0);

    private bool StopsAt(PipePart part, BlockSide side) =>
        side == part.Facing && Kind(part) is { Device: not PipeDevice.None };

    private IEnumerable<HashSet<PipePart>> Pieces(IEnumerable<PipePart> parts)
    {
        var left = parts.ToHashSet();
        while (left.Count > 0)
        {
            var first = left.First();
            left.Remove(first);
            var piece = new HashSet<PipePart> { first };
            var next = new Queue<PipePart>(piece);
            while (next.TryDequeue(out var part))
                for (int s = 0; s < BlockSides.Count; s++)
                {
                    var side = (BlockSide)s;
                    if (_grid.Joined(part, side) is not { } to || !left.Contains(to) || StopsAt(part, side) || StopsAt(to, side.Opposite())) continue;
                    left.Remove(to);
                    piece.Add(to);
                    next.Enqueue(to);
                }
            yield return piece;
        }
    }

    /// <summary>Notes again which of these parts do something, so plain pipes cost nothing.</summary>
    private void FindWork(HashSet<PipePart> parts)
    {
        _devices.RemoveAll(parts.Contains);
        _openings.RemoveAll(o => parts.Contains(o.Part));
        _plates.RemoveAll(parts.Contains);
        foreach (var part in parts)
        {
            if (!_netOf.ContainsKey(part) || Kind(part) is not { } kind) continue;
            if (kind.Device != PipeDevice.None) _devices.Add(part);
            if (kind.Passes > 0f) _plates.Add(part);
            if (kind.VentArea > 0f) _openings.Add(new Opening { Part = part, Side = part.Facing, Vent = true, Switched = true });
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                if (part.HasEnd(side) && _grid.Joined(part, side) == null) _openings.Add(new Opening { Part = part, Side = side, Vent = false, Switched = StopsAt(part, side) && kind.Device != PipeDevice.Through });
            }
        }
    }
}

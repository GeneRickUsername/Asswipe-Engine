using System.Numerics;
using Asswipe.Shared.Data.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// Where the spaces lie. Each one is a place of its own, such as a ship, a station or a piece of a planet. They all share one set
/// of coordinates, in which they lie so far apart that nothing in one can touch, see or hear another, and close enough to the
/// origin that floats are still good to a millimetre or two. The first one, slot 0, is the map, at the origin.
/// </summary>
public sealed class SpaceMap(double apart)
{
    /// <summary>One more step out than this and floats get too coarse.</summary>
    private const int Steps = 3;

    // Every place on a lattice, the nearest to the origin first.
    private static readonly Vector3D<double>[] Lattice = (
        from x in Enumerable.Range(-Steps, Steps * 2 + 1)
        from y in Enumerable.Range(-Steps, Steps * 2 + 1)
        from z in Enumerable.Range(-Steps, Steps * 2 + 1)
        orderby x * x + y * y + z * z, Math.Abs(y), y, x, z
        select new Vector3D<double>(x, y, z)).ToArray();

    /// <summary>How big the worlds are that fit the nearest of the wide places (m), how much bigger those of each next ring, and how many rings there are.</summary>
    private const double WideRoom = 20_000, WideGrowth = 8;
    private const int WideRings = 5;

    // Where worlds lie that are too big for the lattice. Each ring is four times as far out as what fits in it.
    private static readonly (Vector3D<double> Middle, double Room)[] Wide = (
        from ring in Enumerable.Range(0, WideRings)
        let room = WideRoom * Math.Pow(WideGrowth, ring)
        from way in (Vector3D<double>[])[new(0, 1, 0), new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1), new(0, -1, 0)]
        select (way * (room * 4), room)).ToArray();

    private readonly SortedSet<int> _open = [0];
    // SlotAt runs for each physics and audio ray. Enumerating a SortedSet allocates a stack.
    private int[] _slots = [0];
    private readonly Dictionary<int, TurningFrame> _moving = new();

    /// <summary>Whole planets, which reach further than halfway to the next space.</summary>
    private readonly Dictionary<int, (Vector3D<double> Center, double Radius, double Solid)> _worlds = new();

    /// <summary>The open spaces that lie deep in the rock of a planet, where nothing of the planet itself ever is.</summary>
    private int[] _buried = [];

    /// <summary>How many small places there are, the map's with them.</summary>
    public static int Most => Lattice.Length;

    /// <summary>All small places lie less than this from the origin along each axis (m).</summary>
    public double Extent => (Steps + 0.5) * apart;

    /// <summary>A small place, and not the map or one for a big world.</summary>
    public static bool IsSmall(int slot) => slot > 0 && slot < Most;

    /// <summary>Everything in a ball belongs to a space, and no other opens where it would be in the way. A radius of 0 ends that.</summary>
    /// <param name="solid">Less than this from its middle there is only rock (m). Small spaces may lie there, so that a planet doesn't take the room of them all.</param>
    public void Hold(int slot, in Vector3D<double> center, double radius, double solid = 0)
    {
        if (radius > 0.0)
        {
            var world = (center, radius, solid);
            if (_worlds.TryGetValue(slot, out var known) && known == world) return;
            _worlds[slot] = world;
        }
        else if (!_worlds.Remove(slot)) return;
        Dig();
    }

    /// <summary>No planet is there any more.</summary>
    public void LetGo()
    {
        _worlds.Clear();
        Dig();
    }

    private void Dig() => _buried = _worlds.Count == 0 ? [] : _open.Where(slot => IsSmall(slot) && _worlds.Any(w => w.Key != slot && Under(Middle(slot), w.Value.Center, w.Value.Solid))).ToArray();

    private bool Under(in Vector3D<double> middle, in Vector3D<double> center, double solid) => (middle - center).Length + apart * 0.5 <= solid;

    private bool Taken(int slot, double reach)
    {
        var middle = Middle(slot);
        foreach (var (other, world) in _worlds)
            if (other != slot && (middle - world.Center).Length < world.Radius + reach && !(IsSmall(slot) && Under(middle, world.Center, world.Solid))) return true;
        return false;
    }

    /// <summary>There is more than the map.</summary>
    public bool Several => _open.Count > 1;

    public IEnumerable<int> Open => _open;

    public Vector3D<double> Middle(int slot) => IsSmall(slot) ? Lattice[slot] * apart : slot >= Most && slot < Most + Wide.Length ? Wide[slot - Most].Middle : default;

    /// <summary>The lowest slot nobody has. -1 when all are taken.</summary>
    public int Free()
    {
        for (int slot = 1; slot < Most; slot++) if (!_open.Contains(slot) && !Taken(slot, apart * 0.5)) return slot;
        return -1;
    }

    /// <summary>The lowest slot nobody has with room for a world that reaches this far from its middle (m). -1 when there is none.</summary>
    public int FreeFor(double reach)
    {
        if (reach <= apart * 0.5) return Free();
        for (int i = 0; i < Wide.Length; i++)
            if (Wide[i].Room >= reach && !_open.Contains(Most + i) && !Taken(Most + i, reach)) return Most + i;
        return -1;
    }

    public void Add(int slot)
    {
        if (slot <= 0 || slot >= Most + Wide.Length || !_open.Add(slot)) return;
        _slots = [.. _open];
        Dig();
    }

    public void Close(int slot)
    {
        _worlds.Remove(slot);
        if (slot > 0 && _open.Remove(slot)) _slots = [.. _open];
        Dig();
    }

    /// <summary>What is felt (g) somewhere of how a space moves, where no world or machine pulls. Nothing in one that doesn't.</summary>
    public Vector3 PullAt(int slot, in Vector3D<double> at) => _moving.TryGetValue(slot, out var frame) ? frame.PullAt(at - Middle(slot)) : Vector3.Zero;

    /// <summary>The push to the side (m/s^2) on something that moves in a space.</summary>
    public Vector3 Drift(int slot, Vector3 velocity) => _moving.TryGetValue(slot, out var frame) ? frame.Drift(velocity) : Vector3.Zero;

    /// <summary>The speed (m/s) from which on a space's own movement speeds nothing up any more.</summary>
    public float MostSpeed(int slot) => _moving.TryGetValue(slot, out var frame) ? frame.MostSpeed : float.PositiveInfinity;

    /// <summary>Whatever pulls in a space only comes from how it moves.</summary>
    public bool Moves(int slot) => _moving.ContainsKey(slot);

    /// <summary>What is felt of how a space itself moves is all the gravity it has of its own.</summary>
    public void Move(int slot, in TurningFrame frame) => _moving[slot] = frame;

    public void Still() => _moving.Clear();

    /// <summary>The space a point is in: of the ones that are open, the one with the nearest middle.</summary>
    public int SlotAt(in Vector3D<double> at)
    {
        if (!Several) return 0;
        foreach (int slot in _buried) if ((Middle(slot) - at).LengthSquared < apart * apart * 0.25) return slot;
        foreach (var (slot, world) in _worlds) if (_open.Contains(slot) && (at - world.Center).LengthSquared < world.Radius * world.Radius) return slot;
        int best = 0;
        double nearest = double.MaxValue;
        foreach (int slot in _slots)
        {
            double off = (Middle(slot) - at).LengthSquared;
            // No other lattice point can be closer inside half the spacing.
            if (off < apart * apart * 0.25) return slot;
            if (off >= nearest) continue;
            (best, nearest) = (slot, off);
        }
        return best;
    }
}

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
    private const int Steps = 2;

    // Every place on a lattice, the nearest to the origin first.
    private static readonly Vector3D<double>[] Lattice = (
        from x in Enumerable.Range(-Steps, Steps * 2 + 1)
        from y in Enumerable.Range(-Steps, Steps * 2 + 1)
        from z in Enumerable.Range(-Steps, Steps * 2 + 1)
        orderby x * x + y * y + z * z, Math.Abs(y), y, x, z
        select new Vector3D<double>(x, y, z)).ToArray();

    private readonly SortedSet<int> _open = [0];
    // SlotAt runs for each physics and audio ray. Enumerating a SortedSet allocates a stack.
    private int[] _slots = [0];
    private readonly Dictionary<int, TurningFrame> _moving = new();

    /// <summary>Whole planets, which reach further than halfway to the next space.</summary>
    private readonly Dictionary<int, (Vector3D<double> Center, double Radius)> _worlds = new();

    public static int Most => Lattice.Length;

    /// <summary>Everything in a ball belongs to a space, and no other opens where it would be in the way. A radius of 0 ends that.</summary>
    public void Hold(int slot, in Vector3D<double> center, double radius)
    {
        if (radius > 0.0) _worlds[slot] = (center, radius); else _worlds.Remove(slot);
    }

    /// <summary>No planet is there any more.</summary>
    public void LetGo() => _worlds.Clear();

    private bool Taken(int slot)
    {
        foreach (var (other, world) in _worlds) if (other != slot && (Middle(slot) - world.Center).Length < world.Radius + apart * 0.5) return true;
        return false;
    }

    /// <summary>There is more than the map.</summary>
    public bool Several => _open.Count > 1;

    public IEnumerable<int> Open => _open;

    public Vector3D<double> Middle(int slot) => slot > 0 && slot < Most ? Lattice[slot] * apart : default;

    /// <summary>The lowest slot nobody has. -1 when all are taken.</summary>
    public int Free()
    {
        for (int slot = 1; slot < Most; slot++) if (!_open.Contains(slot) && !Taken(slot)) return slot;
        return -1;
    }

    public void Add(int slot)
    {
        if (slot > 0 && slot < Most && _open.Add(slot)) _slots = [.. _open];
    }

    public void Close(int slot)
    {
        _worlds.Remove(slot);
        if (slot > 0 && _open.Remove(slot)) _slots = [.. _open];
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

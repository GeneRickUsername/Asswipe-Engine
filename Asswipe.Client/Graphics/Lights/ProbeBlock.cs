using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>
/// A box of light probes that belongs to a space, and which of them still have to be traced. The ones near the camera go first.
/// Every probe that has to be is traced more than once, since each time light gets one bounce further and old light gets weaker.
/// </summary>
public sealed class ProbeBlock
{
    /// <summary>Probes wait in lines by how many steps they are from the camera. The last one has all the others.</summary>
    private const int Lines = 64;

    /// <summary>How often each one still has to be traced, and whether it is this round.</summary>
    private readonly byte[] _left;
    private readonly bool[] _waits;
    private readonly List<int> _again = [];
    private readonly List<int>[] _lines = new List<int>[Lines];
    private readonly byte _rounds;
    private int _waiting;
    private Vector3 _sortedFor;
    private bool _sorted;

    public Vector3 Origin { get; }
    public float Spacing { get; }
    public (int X, int Y, int Z) Dims { get; }
    public int Count => Dims.X * Dims.Y * Dims.Z;
    public int Waiting => _waiting;
    /// <summary>Every probe has been traced as often as it should be.</summary>
    public bool Settled => _waiting == 0 && _again.Count == 0;

    private ProbeBlock(Vector3 origin, float spacing, (int, int, int) dims, int rounds)
    {
        (Origin, Spacing, Dims, _rounds) = (origin, spacing, dims, (byte)Math.Clamp(rounds, 1, byte.MaxValue));
        (_left, _waits) = (new byte[Count], new bool[Count]);
        for (int i = 0; i < Lines; i++) _lines[i] = [];
        DisturbAll();
    }

    /// <summary>A block round everything between two corners, as fine as the number of probes allows.</summary>
    public static ProbeBlock Around(Vector3 min, Vector3 max, float finest, int most, int rounds)
    {
        for (float spacing = finest; ; spacing *= 1.25f)
        {
            // One step further out on every side, so that outer walls have probes on both.
            Vector3 size = (max - min) / spacing;
            var dims = ((int)MathF.Ceiling(size.X) + 3, (int)MathF.Ceiling(size.Y) + 3, (int)MathF.Ceiling(size.Z) + 3);
            if ((long)dims.Item1 * dims.Item2 * dims.Item3 > most) continue;
            Vector3 spare = (new Vector3(dims.Item1 - 1, dims.Item2 - 1, dims.Item3 - 1) - size) * 0.5f;
            return new ProbeBlock(min - spare * spacing, spacing, dims, rounds);
        }
    }

    public bool Holds(Vector3 min, Vector3 max)
    {
        Vector3 end = Origin + new Vector3(Dims.X - 1, Dims.Y - 1, Dims.Z - 1) * Spacing;
        return min.X >= Origin.X && min.Y >= Origin.Y && min.Z >= Origin.Z && max.X <= end.X && max.Y <= end.Y && max.Z <= end.Z;
    }

    public Vector3 At(int probe) => Origin + new Vector3(probe % Dims.X, probe / Dims.X % Dims.Y, probe / (Dims.X * Dims.Y)) * Spacing;

    /// <summary>Has the probes round a place traced again.</summary>
    public void Disturb(Vector3 at, float reach)
    {
        (int From, int To) Range(float x, float origin, int dim) =>
            ((int)Math.Clamp(MathF.Ceiling((x - reach - origin) / Spacing), 0f, dim), (int)Math.Clamp(MathF.Floor((x + reach - origin) / Spacing) + 1f, 0f, dim));
        var (x0, x1) = Range(at.X, Origin.X, Dims.X);
        var (y0, y1) = Range(at.Y, Origin.Y, Dims.Y);
        var (z0, z1) = Range(at.Z, Origin.Z, Dims.Z);
        for (int z = z0; z < z1; z++)
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int probe = (z * Dims.Y + y) * Dims.X + x;
                    if (Vector3.DistanceSquared(At(probe), at) <= reach * reach) Wait(probe);
                }
        _sorted = false;
    }

    public void DisturbAll()
    {
        for (int probe = 0; probe < Count; probe++) Wait(probe);
        _sorted = false;
    }

    /// <summary>The next probes to trace, the nearest to the camera first.</summary>
    public int Take(Vector3 camera, Span<uint> into)
    {
        if (_waiting == 0) NextRound();
        if (_waiting == 0) return 0;
        if (!_sorted || Vector3.DistanceSquared(camera, _sortedFor) > 4f * Spacing * Spacing) Sort(camera);
        int taken = 0;
        foreach (var line in _lines)
            while (line.Count > 0 && taken < into.Length)
            {
                int probe = line[^1];
                line.RemoveAt(line.Count - 1);
                _waits[probe] = false;
                if (--_left[probe] > 0) _again.Add(probe);
                into[taken++] = (uint)probe;
            }
        _waiting -= taken;
        return taken;
    }

    private void NextRound()
    {
        foreach (int probe in _again)
        {
            if (_waits[probe] || _left[probe] == 0) continue;
            _waits[probe] = true;
            _waiting++;
        }
        _again.Clear();
        _sorted = false;
    }

    private void Wait(int probe)
    {
        _left[probe] = _rounds;
        if (_waits[probe]) return;
        _waits[probe] = true;
        _waiting++;
    }

    private void Sort(Vector3 camera)
    {
        foreach (var line in _lines) line.Clear();
        for (int probe = 0; probe < Count; probe++)
            if (_waits[probe]) _lines[Math.Min(Lines - 1, (int)(Vector3.Distance(At(probe), camera) / Spacing))].Add(probe);
        (_sorted, _sortedFor) = (true, camera);
    }
}

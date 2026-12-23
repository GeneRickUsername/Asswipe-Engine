using System.Numerics;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Globs;

/// <summary>
/// Gets a frame's patches ready for the shaders: the films first and the pools after them, each with the list of patches
/// whose field meets its own. The closest come first when there are too many, and landed drops only get what is left over.
/// </summary>
public sealed class GlobLinker
{
    private readonly Dictionary<(int, int, int), List<int>> _buckets = new();
    private readonly Stack<List<int>> _spare = new();
    private readonly List<(float Gap, int Index)> _close = new();
    private readonly List<GpuPuddle> _pools = new();
    private bool[] _pool = [];

    /// <summary>Sorts and links <paramref name="puddles"/> in place. Returns how many of them, from the start, are films.</summary>
    public int Link(Span<GpuPuddle> puddles, float poolDepth)
    {
        Fill(puddles);
        // Next to a pool the skin rises too, so those are drawn like pools.
        if (_pool.Length < puddles.Length) _pool = new bool[puddles.Length];
        for (int i = 0; i < puddles.Length; i++)
        {
            _pool[i] = puddles[i].Depth > poolDepth;
            if (_pool[i]) continue;
            FindClose(puddles, i);
            foreach (var (_, j) in _close) _pool[i] |= puddles[j].Depth > poolDepth;
        }
        _pools.Clear();
        int films = 0;
        for (int i = 0; i < puddles.Length; i++)
            if (_pool[i]) _pools.Add(puddles[i]);
            else puddles[films++] = puddles[i];
        for (int i = 0; i < _pools.Count; i++) puddles[films + i] = _pools[i];

        if (films < puddles.Length) Fill(puddles); // they moved
        for (int i = 0; i < puddles.Length; i++)
        {
            FindClose(puddles, i);
            var near = new GpuPuddle.NearSteps();
            for (int k = 0; k < Math.Min(_close.Count, GpuPuddle.NearSteps.Count); k++) near[k] = _close[k].Index - i;
            puddles[i].Near = near;
        }
        return films;
    }

    private float _size;

    private (int X, int Y, int Z) Bucket(Vector3 p) => ((int)MathF.Floor(p.X / _size), (int)MathF.Floor(p.Y / _size), (int)MathF.Floor(p.Z / _size));

    private void Fill(ReadOnlySpan<GpuPuddle> puddles)
    {
        foreach (var list in _buckets.Values) { list.Clear(); _spare.Push(list); }
        _buckets.Clear();
        _size = 0.01f;
        foreach (ref readonly var p in puddles) _size = MathF.Max(_size, 2f * p.Reach); // two that meet are never two buckets apart
        for (int i = 0; i < puddles.Length; i++)
        {
            var key = Bucket(puddles[i].Center);
            if (!_buckets.TryGetValue(key, out var list)) _buckets[key] = list = _spare.TryPop(out var old) ? old : new List<int>();
            list.Add(i);
        }
    }

    private void FindClose(ReadOnlySpan<GpuPuddle> puddles, int i)
    {
        _close.Clear();
        ref readonly var me = ref puddles[i];
        var (x, y, z) = Bucket(me.Center);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!_buckets.TryGetValue((x + dx, y + dy, z + dz), out var list)) continue;
                    foreach (int j in list)
                    {
                        if (j == i) continue;
                        float gap = Vector3.Distance(me.Center, puddles[j].Center) - me.Reach - puddles[j].Reach;
                        if (gap < 0f) _close.Add((gap + (puddles[j].Along.W > 0f ? 1e6f : 0f), j));
                    }
                }
        _close.Sort();
    }
}

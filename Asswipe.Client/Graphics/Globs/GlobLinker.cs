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
    private readonly (float Gap, int Index)[] _close = new (float, int)[GpuPuddle.NearSteps.Count];
    private GpuPuddle[] _ordered = [];
    private int[] _destination = [];

    /// <summary>Find neighbours once, then remap their indices after the stable film/pool split.</summary>
    public int Link(Span<GpuPuddle> puddles, float poolDepth)
    {
        if (puddles.IsEmpty) return 0;
        Fill(puddles);
        if (_ordered.Length < puddles.Length)
        {
            _ordered = new GpuPuddle[puddles.Length];
            _destination = new int[puddles.Length];
        }
        int films = 0;
        for (int i = 0; i < puddles.Length; i++)
        {
            bool pool = FindClose(puddles, i, poolDepth, out int count);
            _destination[i] = pool ? -1 : films++;
            var near = new GpuPuddle.NearSteps();
            for (int k = 0; k < count; k++) near[k] = _close[k].Index + 1;
            puddles[i].Near = near;
        }

        int next = films;
        for (int i = 0; i < puddles.Length; i++)
            if (_destination[i] < 0) _destination[i] = next++;
        for (int i = 0; i < puddles.Length; i++)
        {
            int dest = _destination[i];
            ref var patch = ref _ordered[dest];
            patch = puddles[i];
            for (int k = 0; k < GpuPuddle.NearSteps.Count && patch.Near[k] != 0; k++)
                patch.Near[k] = _destination[patch.Near[k] - 1] - dest;
        }
        _ordered.AsSpan(0, puddles.Length).CopyTo(puddles);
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

    private bool FindClose(ReadOnlySpan<GpuPuddle> puddles, int i, float poolDepth, out int count)
    {
        count = 0;
        bool pool = puddles[i].Depth > poolDepth;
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
                        ref readonly var other = ref puddles[j];
                        float reach = me.Reach + other.Reach;
                        float d2 = Vector3.DistanceSquared(me.Center, other.Center);
                        if (d2 >= reach * reach) continue;
                        // Even neighbours outside the shader budget can raise the film.
                        pool |= other.Depth > poolDepth;
                        float gap = MathF.Sqrt(d2) - reach + (other.Along.W > 0f ? 1e6f : 0f);
                        int at = count;
                        while (at > 0)
                        {
                            var prev = _close[at - 1];
                            if (prev.Gap < gap || (prev.Gap == gap && prev.Index < j)) break;
                            if (at < _close.Length) _close[at] = prev;
                            at--;
                        }
                        if (at == _close.Length) continue;
                        _close[at] = (gap, j);
                        if (count < _close.Length) count++;
                    }
                }
        return pool;
    }
}

using System.Numerics;
using Asswipe.Shared.Prototypes.Graphics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>
/// The bounced light that is remembered, in chunks that belong to a place in a space, and which of them to trace next. A chunk is made
/// when something in sight needs it. It is traced a number of times and then left alone, until a light or a wall near it changes. It stays
/// when nobody looks any more, and goes when the memory is needed for others.
/// </summary>
public sealed class ProbeCache(int most, BounceLightPrototype rules)
{
    /// <summary>After a sudden change what was there is worth no more than one pass, and next to something that keeps moving about seven.</summary>
    private const int Sudden = 1, Gradual = 7;
    /// <summary>Passes until a chunk is shown in full.</summary>
    private const float Trusted = 3f;
    /// <summary>A chunk that finds no room makes this share of the others go.</summary>
    private const int Clearing = 16;

    private readonly Dictionary<ProbeKey, ProbeChunk> _chunks = new();
    private readonly List<ProbeChunk> _pending = [];
    private readonly Stack<int> _free = new(Enumerable.Range(0, most).Reverse());
    private readonly PriorityQueue<ProbeChunk, float> _next = new();
    /// <summary>For each space, what its chunks lie in. Chunks that go don't make it smaller, until many do.</summary>
    private readonly Dictionary<int, (Vector3 Low, Vector3 High)> _bounds = new();
    private double _fullSince = double.NegativeInfinity;

    public int Most => most;
    public int Count => _chunks.Count;
    public IEnumerable<ProbeChunk> Chunks => _chunks.Values;
    /// <summary>Chunks that were forgotten since this was last emptied.</summary>
    public List<ProbeKey> Gone { get; } = [];
    /// <summary>Chunks in sight that aren't finished, as of the last frame.</summary>
    public int Waiting { get; private set; }

    public ProbeChunk? Find(in ProbeKey key) => _chunks.GetValueOrDefault(key);

    /// <summary>What share of the light a pass brings the next one has to be, when a chunk was traced that often.</summary>
    public static float Share(int passes) => passes == 0 ? 1f : MathF.Min(0.5f, 1f / MathF.Max(passes - 1, 1));

    /// <summary>How far a chunk is shown once it has been traced that often: it fades in.</summary>
    public static float Trust(int passes) => MathF.Min(1f, passes / Trusted);

    /// <summary>Something uses a chunk: a pixel, or light that is thrown back.</summary>
    public ProbeChunk? See(in ProbeKey key, bool pixel, double now)
    {
        if (!_chunks.TryGetValue(key, out var chunk))
        {
            if (_free.Count == 0) MakeRoom(now);
            if (!_free.TryPop(out int slot)) return null;
            _chunks[key] = chunk = new ProbeChunk(key, slot);
            Widen(key);
        }
        chunk.Used = now;
        if (pixel) chunk.Looked = now;
        if (chunk.Passes >= rules.Passes) return chunk;
        if (!pixel) chunk.Wanted = true;
        List(chunk);
        return chunk;
    }

    /// <summary>The light round a place changed.</summary>
    /// <param name="gradual">It keeps changing, as next to something that moves.</param>
    public void Disturb(int space, Vector3 at, float reach, bool gradual)
    {
        // Ground far from the camera changes a lot, and nothing is known there.
        if (!_bounds.TryGetValue(space, out var all) || Vector3.DistanceSquared(at, Vector3.Clamp(at, all.Low, all.High)) > reach * reach) return;
        int through = 0;
        for (int level = 0; level < ProbeTable.Levels; level++)
        {
            var (from, to) = (ProbeKey.At(space, level, at - new Vector3(reach)), ProbeKey.At(space, level, at + new Vector3(reach)));
            long boxes = (long)(to.X - from.X + 1) * (to.Y - from.Y + 1) * (to.Z - from.Z + 1);
            if (boxes > _chunks.Count)
            {
                through |= 1 << level;
                continue;
            }
            for (int z = from.Z; z <= to.Z; z++)
                for (int y = from.Y; y <= to.Y; y++)
                    for (int x = from.X; x <= to.X; x++)
                        if (_chunks.TryGetValue(new ProbeKey(space, level, x, y, z), out var chunk)) Reach(chunk, at, reach, gradual);
        }
        if (through != 0) foreach (var chunk in _chunks.Values) if (chunk.Key.Space == space && (through >> chunk.Key.Level & 1) != 0) Reach(chunk, at, reach, gradual);
    }

    public void DisturbAll(int space)
    {
        foreach (var chunk in _chunks.Values) if (chunk.Key.Space == space) Restart(chunk, Sudden);
    }

    /// <summary>Forgets a space, or everything.</summary>
    public void Forget(int? space = null)
    {
        foreach (var chunk in _chunks.Values.Where(c => space == null || c.Key.Space == space).ToList()) Remove(chunk);
        Measure();
    }

    /// <summary>
    /// The chunks to trace this frame: what is in sight and has nothing yet, then what changed, then what is only not quite finished. The longer one waits the
    /// sooner it is its turn. Their passes count from here on.
    /// </summary>
    /// <param name="eye">Where the camera is in each space, null where it sees nothing of it (then it can't be traced).</param>
    public void Take(int count, double now, Func<int, Vector3?> eye, List<ProbeChunk> into)
    {
        into.Clear();
        _next.Clear();
        int kept = 0;
        // Thousands wait on a planet, nearly all of them in one space.
        int space = -1;
        Vector3? sees = null;
        for (int i = 0; i < _pending.Count; i++)
        {
            var chunk = _pending[i];
            bool looked = now - chunk.Looked <= rules.SeenFor;
            if (chunk.Key.Space != space) sees = eye(space = chunk.Key.Space);
            if (chunk.Gone || chunk.Passes >= rules.Passes || !looked && !chunk.Wanted || sees is not { } from)
            {
                chunk.Listed = false;
                continue;
            }
            _pending[kept++] = chunk;
            chunk.Waited++;
            float away = MathF.Min(Vector3.Distance(from, chunk.Key.Middle) / ProbeKey.Size(chunk.Key.Level), 30f);
            float urgent = (looked ? 0f : 60f) + (chunk.Passes == 0 ? 0f : chunk.Passes < Gradual ? 40f + chunk.Passes * 10f : 100f + chunk.Passes * 5f) + away - chunk.Waited;
            if (_next.Count < count) _next.Enqueue(chunk, -urgent);
            else _next.EnqueueDequeue(chunk, -urgent);
        }
        _pending.RemoveRange(kept, _pending.Count - kept);
        Waiting = kept;
        while (_next.TryDequeue(out var chunk, out _))
        {
            chunk.Waited = 0;
            into.Add(chunk);
        }
    }

    /// <summary>A chunk was traced once more.</summary>
    public void Traced(ProbeChunk chunk)
    {
        if (++chunk.Passes >= rules.Passes) chunk.Wanted = false;
    }

    private void Reach(ProbeChunk chunk, Vector3 at, float reach, bool gradual)
    {
        Vector3 half = new(ProbeKey.Size(chunk.Key.Level) * 0.5f), off = Vector3.Max(Vector3.Abs(at - chunk.Key.Middle) - half, Vector3.Zero);
        if (off.LengthSquared() <= reach * reach) Restart(chunk, gradual ? Gradual : Sudden);
    }

    private void Widen(in ProbeKey key)
    {
        Vector3 half = new(ProbeKey.Size(key.Level) * 0.5f), low = key.Middle - half, high = key.Middle + half;
        _bounds[key.Space] = _bounds.TryGetValue(key.Space, out var all) ? (Vector3.Min(all.Low, low), Vector3.Max(all.High, high)) : (low, high);
    }

    private void Measure()
    {
        _bounds.Clear();
        foreach (var key in _chunks.Keys) Widen(key);
    }

    private void Restart(ProbeChunk chunk, int worth)
    {
        if (chunk.Passes <= worth) return;
        chunk.Passes = worth;
        List(chunk);
    }

    private void List(ProbeChunk chunk)
    {
        if (chunk.Listed) return;
        chunk.Listed = true;
        _pending.Add(chunk);
    }

    /// <summary>Forgets what was not used for longest.</summary>
    private void MakeRoom(double now)
    {
        if (now == _fullSince) return; // everything there is is in use
        var old = _chunks.Values.Where(c => now - c.Used > rules.SeenFor).OrderBy(c => c.Used).Take(Math.Max(1, most / Clearing)).ToList();
        if (old.Count == 0) _fullSince = now;
        foreach (var chunk in old) Remove(chunk);
        if (old.Count > 0) Measure();
    }

    private void Remove(ProbeChunk chunk)
    {
        _chunks.Remove(chunk.Key);
        chunk.Gone = true;
        _free.Push(chunk.Slot);
        Gone.Add(chunk.Key);
    }
}

using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>
/// Tells the shaders where the chunks near the camera are in the buffer of probes. For each space in sight and each level it has a window of
/// chunks round the camera. What is seen through a wormhole has windows too, round the place it is seen from. A chunk keeps its entry while the
/// window moves over it. Only this index follows the camera, not the light.
/// </summary>
public sealed class ProbeTable
{
    // As in probes.glsl.
    public const int Sights = 4, Beyond = 2, Frames = Sights + Beyond, Levels = 5, Window = 32;
    /// <summary>Entries that lie next to each other along x: the least that is sent to the graphics card.</summary>
    public const int Row = Window;
    private const int PerLevel = Window * Window * Window;
    public const int Size = Frames * Levels * PerLevel;

    private readonly int[] _spaces = Enumerable.Repeat(-1, Frames).ToArray();
    private readonly (int X, int Y, int Z)[] _bases = new (int, int, int)[Frames * Levels];

    /// <summary>0: nothing there. Else the slot of the chunk, plus one.</summary>
    public uint[] Entries { get; } = new uint[Size];
    /// <summary>Rows that changed since this was last emptied.</summary>
    public HashSet<int> Changed { get; } = [];

    public int SpaceOf(int frame) => _spaces[frame];
    public (int X, int Y, int Z) Base(int frame, int level) => _bases[frame * Levels + level];

    /// <summary>Has a frame show a space round a place.</summary>
    public void Place(int frame, int space, Vector3 eye, ProbeCache cache)
    {
        bool other = _spaces[frame] != space;
        _spaces[frame] = space;
        int anew = 0; // levels, as bits
        for (int level = 0; level < Levels; level++)
        {
            var at = ProbeKey.At(space, level, eye);
            var first = (at.X - Window / 2, at.Y - Window / 2, at.Z - Window / 2);
            int index = frame * Levels + level;
            var before = _bases[index];
            if (!other && before == first) continue;
            _bases[index] = first;
            if (other || Math.Abs(first.Item1 - before.X) >= Window || Math.Abs(first.Item2 - before.Y) >= Window || Math.Abs(first.Item3 - before.Z) >= Window)
            {
                Clear(index);
                anew |= 1 << level;
                continue;
            }
            for (int z = first.Item3; z < first.Item3 + Window; z++)
                for (int y = first.Item2; y < first.Item2 + Window; y++)
                {
                    bool row = z < before.Z || z >= before.Z + Window || y < before.Y || y >= before.Y + Window;
                    for (int x = first.Item1; x < first.Item1 + Window; x++)
                    {
                        // What was in the window before has its entry.
                        if (!row && x >= before.X && x < before.X + Window) continue;
                        Write(index, x, y, z, cache.Find(new ProbeKey(space, level, x, y, z)) is { Passes: > 0 } chunk ? (uint)chunk.Slot + 1 : 0);
                    }
                }
        }
        if (anew == 0) return;
        // A whole window has far more entries than there are chunks.
        foreach (var chunk in cache.Chunks)
            if (chunk.Passes > 0 && chunk.Key.Space == space && (anew >> chunk.Key.Level & 1) != 0 && Holds(frame, chunk.Key))
                Write(frame * Levels + chunk.Key.Level, chunk.Key.X, chunk.Key.Y, chunk.Key.Z, (uint)chunk.Slot + 1);
    }

    /// <summary>Whether a frame shows the piece of the world that a chunk stands for.</summary>
    public bool Holds(int frame, in ProbeKey key)
    {
        if (_spaces[frame] != key.Space) return false;
        var first = _bases[frame * Levels + key.Level];
        return (uint)(key.X - first.X) < Window && (uint)(key.Y - first.Y) < Window && (uint)(key.Z - first.Z) < Window;
    }

    /// <summary>Takes a frame out of use.</summary>
    public void Leave(int frame) => _spaces[frame] = -1;

    /// <summary>A chunk has something to show from now on (or nothing, without a slot).</summary>
    public void Set(in ProbeKey key, int? slot)
    {
        for (int frame = 0; frame < Frames; frame++)
        {
            if (Holds(frame, key)) Write(frame * Levels + key.Level, key.X, key.Y, key.Z, slot is { } at ? (uint)at + 1 : 0);
        }
    }

    /// <summary>The number of an entry, as the shaders count them.</summary>
    public static int Entry(int frame, int level, int x, int y, int z) =>
        (((frame * Levels + level) * Window + (z & Window - 1)) * Window + (y & Window - 1)) * Window + (x & Window - 1);

    /// <summary>The chunk that an entry stood for, when the windows were like that.</summary>
    public static ProbeKey Read(int entry, ReadOnlySpan<int> spaces, ReadOnlySpan<(int X, int Y, int Z)> bases)
    {
        int index = entry / PerLevel;
        var first = bases[index];
        static int Along(int at, int first) => first + ((at - first) & Window - 1);
        return new ProbeKey(spaces[index / Levels], index % Levels, Along(entry & Window - 1, first.X), Along(entry / Window & Window - 1, first.Y), Along(entry / (Window * Window) & Window - 1, first.Z));
    }

    public void Copy(Span<int> spaces, Span<(int X, int Y, int Z)> bases)
    {
        _spaces.CopyTo(spaces);
        _bases.CopyTo(bases);
    }

    private void Clear(int index)
    {
        for (int row = index * PerLevel / Row; row < (index + 1) * PerLevel / Row; row++)
        {
            var entries = Entries.AsSpan(row * Row, Row);
            if (!entries.ContainsAnyExcept(0u)) continue;
            entries.Clear();
            Changed.Add(row);
        }
    }

    private void Write(int index, int x, int y, int z, uint value)
    {
        int entry = Entry(index / Levels, index % Levels, x, y, z);
        if (Entries[entry] == value) return;
        Entries[entry] = value;
        Changed.Add(entry / Row);
    }
}

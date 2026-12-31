using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>Which piece of which space: counted in chunks from the middle of the space's coordinates. Each level has its probes twice as far apart
/// as the one before.</summary>
public readonly record struct ProbeKey(int Space, int Level, int X, int Y, int Z)
{
    /// <summary>Probes along a chunk (PROBE_SIDE in probes.glsl).</summary>
    public const int Side = 4;
    public const int Probes = Side * Side * Side;

    public static float Spacing(int level) => 1 << level;
    /// <summary>Metres along a chunk.</summary>
    public static float Size(int level) => Side * Spacing(level);

    public Vector3 Middle => (new Vector3(X, Y, Z) + new Vector3(0.5f)) * Size(Level);

    /// <summary>The chunk of the widest level that holds this one.</summary>
    public ProbeKey Widest
    {
        get
        {
            int up = ProbeTable.Levels - 1 - Level;
            return new ProbeKey(Space, ProbeTable.Levels - 1, X >> up, Y >> up, Z >> up);
        }
    }

    public static ProbeKey At(int space, int level, Vector3 place)
    {
        Vector3 chunk = place / Size(level);
        return new ProbeKey(space, level, (int)MathF.Floor(chunk.X), (int)MathF.Floor(chunk.Y), (int)MathF.Floor(chunk.Z));
    }

    /// <summary>Which probe of its chunk is nearest to a place in it.</summary>
    public int Nearest(Vector3 place)
    {
        Vector3 cell = place / Spacing(Level) - new Vector3(X, Y, Z) * Side;
        int Along(float v) => Math.Clamp((int)MathF.Floor(v), 0, Side - 1);
        return (Along(cell.Z) * Side + Along(cell.Y)) * Side + Along(cell.X);
    }
}

/// <summary>A piece of the world whose light is remembered.</summary>
public sealed class ProbeChunk(ProbeKey key, int slot)
{
    public ProbeKey Key { get; } = key;
    /// <summary>Its place in the buffer of probes.</summary>
    public int Slot { get; } = slot;
    /// <summary>How often it was traced since its light last changed. 0: never, so there is nothing to show.</summary>
    public int Passes { get; set; }
    /// <summary>When a pixel last used it, and when anything did.</summary>
    public double Looked { get; set; } = double.NegativeInfinity;
    public double Used { get; set; } = double.NegativeInfinity;
    /// <summary>Light that something in sight throws back comes from here, so it is finished even though nobody sees it.</summary>
    public bool Wanted { get; set; }
    /// <summary>Frames since it was last traced.</summary>
    public int Waited { get; set; }
    public bool Listed { get; set; }
    /// <summary>It was forgotten.</summary>
    public bool Gone { get; set; }
}

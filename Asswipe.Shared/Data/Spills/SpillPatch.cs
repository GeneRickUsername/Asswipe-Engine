using Asswipe.Shared.Data.Atmosphere;
using System.Numerics;
using Asswipe.Shared.Data.Reactions;

namespace Asswipe.Shared.Data.Spills;

/// <summary>What lies on one surface of one cell: liquid, powder or both.</summary>
public sealed class SpillPatch
{
    internal SpillPatch(int id, SpillCell cell, Vector3 at, Vector3 normal, GasMix holds, bool afloat)
    {
        Id = id;
        Cell = cell;
        At = at;
        Normal = normal;
        Holds = holds;
        Afloat = afloat;
    }

    public int Id { get; }
    public SpillCell Cell { get; }
    /// <summary>The middle of it on the surface, from the cell's corner (m).</summary>
    public Vector3 At { get; internal set; }
    /// <summary>Away from the surface.</summary>
    public Vector3 Normal { get; }
    public GasMix Holds { get; }
    /// <summary>It lies on a full cell instead of on a surface.</summary>
    public bool Afloat { get; }
    public ReactionState Reacting { get; } = new();

    public CardinalSide Against => CardinalSides.Nearest(-Normal);
    /// <summary>Where it is in the map's own coordinates.</summary>
    public Vector3 Point => Cell.Corner + At;

    /// <summary>Settled patches are left alone until something near them changes.</summary>
    internal bool Awake { get; set; } = true;
    /// <summary>Litres and kinds when clients were last told.</summary>
    internal (double Litres, int Kinds) Told { get; set; } = (-1.0, -1);
}

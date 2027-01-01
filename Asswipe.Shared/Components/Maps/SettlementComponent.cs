namespace Asswipe.Shared.Components.Maps;

/// <summary>Macro architectural style of a semi-procedural settlement.</summary>
public enum SettlementStyle : byte
{
    Village = 0,
    Town = 1,
    City = 2
}

/// <summary>Road surface material class along a settlement's street graph.</summary>
public enum SettlementRoadClass : byte
{
    Dirt = 0,
    Cobble = 1,
    Asphalt = 2
}

/// <summary>Per-lot override mode (Lipp et al. 2011 anchored assignments).</summary>
public enum SettlementLotAction : byte
{
    Auto = 0,
    Swap = 1,
    Pin = 2,
    Clear = 3
}

/// <summary>One node of a settlement road graph (lat/lon on a celestial body, or local X/Z when <see cref="SettlementComponent.On"/> is empty).</summary>
public sealed class SettlementNode
{
    public int Id { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public float X { get; set; }
    public float Z { get; set; }
}

/// <summary>One road segment connecting two <see cref="SettlementNode"/>s by ID.</summary>
public sealed class SettlementEdge
{
    public int A { get; set; }
    public int B { get; set; }
    /// <summary>Override width in meters (0 = inherit <see cref="SettlementComponent.RoadWidth"/>).</summary>
    public float Width { get; set; }
}

/// <summary>Persistent artist override on a generated building lot (survives road tweaks and re-seeding).</summary>
public sealed class SettlementLotOverride
{
    public string LotKey { get; set; } = string.Empty;
    public SettlementLotAction Action { get; set; } = SettlementLotAction.Auto;
    public string BuildingId { get; set; } = string.Empty;
    public float YawOffset { get; set; }
}

/// <summary>
/// Semi-procedural settlement (village, town, or city): stores a compact artist-authored road graph, style/density/seed,
/// and sparse anchored lot overrides. Roads conform to the planet surface (with anisotropic contour routing), clear
/// foliage automatically, and auto-pick trim-sheeted modular buildings facing the street.
/// </summary>
public struct SettlementComponent : IComponent
{
    /// <summary>Celestial body ID this settlement sits on (empty = flat map XZ coordinates).</summary>
    public string On;
    public SettlementStyle Style;
    public SettlementRoadClass RoadClass;
    /// <summary>Default road deck width in meters.</summary>
    public float RoadWidth;
    /// <summary>Building packing density (0.1..1.0).</summary>
    public float Density;
    /// <summary>Deterministic RNG seed for building selection and prop scatter.</summary>
    public int Seed;
    /// <summary>When true, long road segments auto-route along terrain contours avoiding steep cliffs and water (Galin 2010).</summary>
    public bool AutoRoute;
    public List<SettlementNode> Nodes;
    public List<SettlementEdge> Edges;
    public List<SettlementLotOverride> Overrides;

    public SettlementComponent()
    {
        On = string.Empty;
        Style = SettlementStyle.Village;
        RoadClass = SettlementRoadClass.Cobble;
        RoadWidth = 6.0f;
        Density = 0.78f;
        Seed = 1337;
        AutoRoute = true;
        Nodes = new List<SettlementNode>();
        Edges = new List<SettlementEdge>();
        Overrides = new List<SettlementLotOverride>();
    }
}

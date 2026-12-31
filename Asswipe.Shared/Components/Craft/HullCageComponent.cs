using Asswipe.Shared.Craft;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Craft;

/// <summary>Attaches a Sprocket-style creased, thickened hollow <see cref="HullCage"/> to a craft, turret, or hull entity.</summary>
public struct HullCageComponent : IComponent
{
    /// <summary>Optional preset name hydrated automatically when <see cref="Data"/> is empty (e.g. ShermanWelded, ShermanCast, PlaneSmooth, BoatHull, StationRing).</summary>
    public string? Preset;
    /// <summary>Compact serialized hull cage data produced by <see cref="CraftDesign.SerializeHull"/>.</summary>
    public string? Data;
    /// <summary>When true, static/kinematic slab colliders are generated for every solid &amp; glass panel.</summary>
    public bool Collide;

    [YamlIgnore] public HullCage? Cage;
    [YamlIgnore] public int LastMeshRevision;

    public HullCageComponent()
    {
        Preset = null;
        Data = null;
        Cage = null;
        Collide = true;
        LastMeshRevision = -1;
    }
}

/// <summary>Attaches a continuous point-to-point structural <see cref="FrameGraph"/> (beams, poles, trusses, grab rails) to an entity.</summary>
public struct FrameGraphComponent : IComponent
{
    /// <summary>Optional preset name hydrated automatically when <see cref="Data"/> is empty (e.g. ChassisBox, SingleBeam, RollCage).</summary>
    public string? Preset;
    /// <summary>Compact serialized frame graph data produced by <see cref="CraftDesign.SerializeFrame"/>.</summary>
    public string? Data;
    public bool Collide;

    [YamlIgnore] public FrameGraph? Graph;
    [YamlIgnore] public int LastMeshRevision;

    public FrameGraphComponent()
    {
        Preset = null;
        Data = null;
        Graph = null;
        Collide = true;
        LastMeshRevision = -1;
    }
}

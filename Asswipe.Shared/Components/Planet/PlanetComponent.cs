using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Planet;

/// <summary>A planet or moon (<c>- type: Planet</c>). Its ground is worked out from these numbers (<see cref="Asswipe.Shared.Data.Ground.PlanetGround"/>).</summary>
public struct PlanetComponent : IComponent
{
    public float Radius;
    /// <summary>The pull at its surface, in g. 0 is 1 g. It weakens with the square of the distance.</summary>
    public float Gravity;
    /// <summary>How far from its center it pulls (m). 0 is everywhere.</summary>
    public float GravityReach;
    /// <summary>From the lowest ground to the highest, roughly (m).</summary>
    public float MaxElevationInMeters;
    /// <summary>Planetary water volume percentage in [0, 1]: 0 = completely dry world, 1 = entire planet submerged several meters above its highest peak.</summary>
    public float WaterLevelRatio;
    /// <summary>How many plates its crust has, and how many small cells they are made of.</summary>
    public int TectonicPointCount;
    public int PlateCellCount;
    public int Seed;
    public List<ProtoId<BiomePrototype>> BiomeList = new(){
        "tundra",
        "polar",
        "grassland"
    };

    public PlanetComponent(float radius = 6371000f)
    {
        Radius = radius;
        MaxElevationInMeters = 50;
        TectonicPointCount = 12;
        PlateCellCount = 500;
    }
}

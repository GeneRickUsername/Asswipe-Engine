using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Planet;

public struct PlanetComponent : IComponent
{
    public float Radius;
    /// <summary>The pull at its surface, in g. 0 is 1 g.</summary>
    public float Gravity;
    /// <summary>How far from its center it pulls (m). 0 is everywhere.</summary>
    public float GravityReach;
    public int ChunkResolution;
    public float WaterLevelRatio;
    public int TectonicPointCount;
    public int PlateCellCount;
    public uint TextureResolution;
    public uint RawHeightTextureId;
    public uint ErodedHeightTextureId;
    public bool IsGenerated;
    public float MaxElevationInMeters;
    public uint MeshId;
    public int Seed;
    public List<ProtoId<BiomePrototype>> BiomeList = new(){
        "tundra",
        "polar",
        "grassland"
    };

    public PlanetComponent(float radius = 6371000f, int chunkResolution = 32)
    {
        Radius = radius;
        ChunkResolution = chunkResolution;
        MaxElevationInMeters = 50;
        TectonicPointCount = 0;
        PlateCellCount = 0;
    }
}
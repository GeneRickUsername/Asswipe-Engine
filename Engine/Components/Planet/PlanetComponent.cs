using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Components.Planet;

public struct PlanetComponent : IComponent
{
    public float Radius;
    public int ChunkResolution;
    public float WaterLevelRatio;
    public int TectonicPointCount;
    public int TextureResolution;
    public int RawHeightTextureId;
    public int ErodedHeightTextureId; 
    public bool IsGenerated;

    public PlanetComponent(float radius = 6371000f, int chunkResolution = 32)
    {
        Radius = radius;
        ChunkResolution = chunkResolution;
    }
}
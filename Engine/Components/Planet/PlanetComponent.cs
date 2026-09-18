namespace Asswipe.Engine.Components.Planet;

public struct PlanetComponent : IComponent
{
    public float Radius;
    public int ChunkResolution;
    public float WaterLevelRatio;
    public int TectonicPointCount;
    public int TextureResolution;
    public uint RawHeightTextureId;
    public uint ErodedHeightTextureId; 
    public bool IsGenerated;

    public PlanetComponent(float radius = 6371000f, int chunkResolution = 32)
    {
        Radius = radius;
        ChunkResolution = chunkResolution;
    }
}
namespace Asswipe.Engine.Components.Planet;

public struct PlanetComponent : IComponent
{
    public float Radius;
    public int ChunkResolution;

    public PlanetComponent(float radius = 6371000f, int chunkResolution = 32)
    {
        Radius = radius;
        ChunkResolution = chunkResolution;
    }
}
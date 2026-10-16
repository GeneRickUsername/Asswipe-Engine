namespace Asswipe.Shared.Components.Planet;

// Marks an entity as a terrain chunk mesh needing processing
public struct TerrainChunkComponent : IComponent
{
    public QuadtreeComponent Node;
    public int Resolution; // e.g., 32x32 vertices per chunk
    public bool IsDirty;
}
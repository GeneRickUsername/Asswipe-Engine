using Asswipe.Engine;

namespace Asswipe.Client.Components.Planet;

/// <summary>
/// Marks an entity as a terrain chunk mesh needing processing
/// </summary>
public struct TerrainChunkComponent : IComponent
{
    public QuadtreeComponent Node;
    public int Resolution; // e.g., 32x32 vertices per chunk
    public bool IsDirty;
}

using Asswipe.Engine;
using BepuPhysics.Collidables;
using BepuPhysics;
using BepuUtilities.Memory;

namespace Asswipe.Client.Components.Planet;

/// <summary>
/// Bepu Physics collider handle and memory tracking for a terrain mesh chunk.
/// </summary>
public struct TerrainColliderComponent : IComponent
{
    public TypedIndex ShapeIndex;
    public StaticHandle StaticHandle;
    public Buffer<Triangle> TriangleBuffer;
    public bool IsCreated;
}

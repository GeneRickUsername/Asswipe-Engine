using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Components.Planet;

// Bepu Physics collider handle for the terrain mesh
public struct TerrainColliderComponent : IComponent
{
    public TypedIndex ShapeIndex;
    public StaticHandle StaticHandle;
    public bool IsCreated;
}
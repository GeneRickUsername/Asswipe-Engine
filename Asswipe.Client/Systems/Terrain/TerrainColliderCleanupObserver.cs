using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Terrain;

public sealed partial class TerrainColliderCleanupObserver : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    public override void RegisterSystem() { }

    // Now accepts the concrete event type, which plays nicely with the source generator
    [Event]
    public void OnTerrainColliderRemoved(ref ComponentRemovedEvent ev)
    {
        if (!(ev.ComponentType == typeof(TerrainColliderComponent) || !ev.Entity.Has(ev.ComponentType)))
            return;

        var collider = ev.Entity.Get<TerrainColliderComponent>();

        if (!collider.IsCreated) return;

        var simulation = _physics.Simulation;
        var pool = _physics.BufferPool;

        if (simulation.Statics.StaticExists(collider.StaticHandle))
            simulation.Statics.Remove(collider.StaticHandle);

        if (collider.ShapeIndex.Exists)
        {
            LogInfo($"{collider.ShapeIndex.Index}");
            LogInfo($"{simulation.Shapes}");
            LogInfo($"{_physics.Simulation.ToString()}");
            ref var meshShape = ref simulation.Shapes.GetShape<Mesh>(collider.ShapeIndex.Index);
            meshShape.Dispose(pool);
            simulation.Shapes.Remove(collider.ShapeIndex);
        }
    }

    public override void Update(float deltaTime) { }
}
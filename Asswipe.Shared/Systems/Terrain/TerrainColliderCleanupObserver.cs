using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Physics;
using BepuPhysics.Collidables;

namespace Asswipe.Shared.Systems;

public sealed class TerrainColliderCleanupObserver : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    public override void RegisterSystem()
    {
        World.Observer<TerrainColliderComponent>("OnTerrainColliderRemoved")
            .Event(Ecs.OnRemove)
            .Each((Entity entity, ref TerrainColliderComponent collider) =>
            {
                // Guard 1: Ignore colliders that were never fully created/initialized
                if (!collider.IsCreated)
                {
                    return;
                }

                var simulation = _physics.Simulation;
                var pool = _physics.BufferPool;

                // Guard 2: Verify the static body exists in Bepu before removing
                if (simulation.Statics.StaticExists(collider.StaticHandle))
                {
                    // Remove static body from simulation (and broad-phase tree)
                    simulation.Statics.Remove(collider.StaticHandle);
                }

                // Guard 3: Verify ShapeIndex validity before retrieving and disposing shape
                if (collider.ShapeIndex.Exists)
                {
                    // Retrieve and dispose the mesh shape (returns triangle buffer to pool)
                    ref var meshShape = ref simulation.Shapes.GetShape<Mesh>(collider.ShapeIndex.Index);
                    meshShape.Dispose(pool);

                    // Remove shape from simulation shape set
                    simulation.Shapes.Remove(collider.ShapeIndex);
                }

                collider.IsCreated = false;
            });
    }
}
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Planet;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Systems;

public sealed class TerrainColliderCleanupObserver : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        world.Observer<TerrainColliderComponent>("OnTerrainColliderRemoved")
            .Event(Ecs.OnRemove)
            .Each((Entity entity, ref TerrainColliderComponent collider) =>
            {
                if (!collider.IsCreated || !world.Has<PhysicsContextComponent>()) return;

                ref var ctx = ref world.GetMut<PhysicsContextComponent>();
                var simulation = ctx.PhysicsContext.Simulation;
                var pool = ctx.PhysicsContext.BufferPool;

                // 1. Remove the static body handle from the simulation
                simulation.Statics.Remove(collider.StaticHandle);

                // 2. Safely retrieve and dispose the mesh shape
                //    (meshShape.Dispose automatically returns the internal triangle buffer to the pool!)
                ref var meshShape = ref simulation.Shapes.GetShape<Mesh>(collider.ShapeIndex.Index);
                meshShape.Dispose(pool);

                // 3. Remove shape from simulation shape set
                simulation.Shapes.Remove(collider.ShapeIndex);

                // DO NOT call pool.Return(ref collider.TriangleBuffer) here! 
                // meshShape.Dispose(pool) already returned it.

                collider.IsCreated = false;
            });
    }
}
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Systems;

public sealed class TerrainPhysicsSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainPhysicsSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                if (!world.Has<PhysicsContextComponent>()) return;

                ref var ctx = ref world.GetMut<PhysicsContextComponent>();
                var simulation = ctx.PhysicsContext.Simulation;
                var pool = ctx.PhysicsContext.BufferPool;

                for (int i = 0; i < it.Count(); i++)
                {
                    var entity = it.Entity(i);

                    // Skip if collider already built or missing render mesh
                    if (entity.Has<TerrainColliderComponent>() || !entity.Has<RenderMeshComponent>())
                        continue;

                    var node = quadtrees[i];
                    var chunk = chunks[i];

                    // 1. Regenerate vertex buffer for Bepu physics allocation
                    (Vector3[] vertices, uint[] indices) = TerrainMeshGenerator.GenerateChunkMeshData(node, chunk.Resolution);

                    // 2. Allocate Bepu triangles
                    int triangleCount = indices.Length / 3;
                    pool.Take<Triangle>(triangleCount, out var triangles);
                        
                    for (int t = 0; t < triangleCount; t++)
                    {
                        triangles[t] = new Triangle(
                            vertices[indices[t * 3]],
                            vertices[indices[t * 3 + 1]],
                            vertices[indices[t * 3 + 2]]
                        );
                    }

                    // 3. Create Bepu Mesh shape and add to static scene
                    var meshShape = new Mesh(triangles, Vector3.One, pool);
                    TypedIndex shapeIndex = simulation.Shapes.Add(meshShape);

                    var staticDescription = new StaticDescription(
                        new RigidPose(Vector3.Zero, Quaternion.Identity),
                        shapeIndex
                    );

                    StaticHandle staticHandle = simulation.Statics.Add(staticDescription);

                    // 4. Attach handle to component for eventual cleanup
                    entity.Set(new TerrainColliderComponent
                    {
                        ShapeIndex = shapeIndex,
                        StaticHandle = staticHandle,
                        IsCreated = true
                    });
                }
            });
    }
}
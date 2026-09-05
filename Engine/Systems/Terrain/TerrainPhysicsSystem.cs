using System;
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;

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

                    // 1. Generate vertex positions and index buffers
                    (Vector3[] vertices, uint[] indices) = TerrainMeshGenerator.GenerateChunkMeshData(node, chunk.Resolution);

                    if (vertices == null || indices == null || indices.Length < 3 || vertices.Length == 0)
                        continue;

                    int triangleCount = indices.Length / 3;

                    // 2. Allocate Bepu typed buffer directly from BufferPool
                    pool.Take(triangleCount, out Buffer<Triangle> triangles);
                    int validTriangles = 0;
                    for (int t = 0; t < triangleCount; t++)
                    {
                        uint i0 = indices[t * 3];
                        uint i1 = indices[t * 3 + 1];
                        uint i2 = indices[t * 3 + 2];

                        // Guard against out-of-bounds indices returned by mesh generator
                        if (i0 >= vertices.Length || i1 >= vertices.Length || i2 >= vertices.Length)
                            continue;

                        triangles[validTriangles++] = new Triangle(
                            vertices[i0],
                            vertices[i1],
                            vertices[i2]
                        );
                    }

                    if (validTriangles == 0)
                    {
                        pool.Return(ref triangles);
                        continue;
                    }

                    // 3. Construct Bepu Mesh (Mesh takes ownership of the triangles buffer)
                    var meshShape = new Mesh(triangles, Vector3.One, pool);
                    TypedIndex shapeIndex = simulation.Shapes.Add(meshShape);

                    var staticDescription = new StaticDescription(
                        new RigidPose(Vector3.Zero, Quaternion.Identity),
                        shapeIndex
                    );

                    StaticHandle staticHandle = simulation.Statics.Add(staticDescription);

                    // 4. Attach handle to entity for teardown tracking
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
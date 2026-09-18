using System;
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Systems.Terrain;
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

                    // Skip non-leaf nodes
                    int childCount = 0;
                    entity.Children((Entity child) => childCount++);
                    if (childCount > 0) continue;

                    // Skip if collider already built or mesh not uploaded yet
                    if (entity.Has<TerrainColliderComponent>() || !entity.Has<RenderMeshComponent>())
                        continue;

                    var node = quadtrees[i];
                    var chunk = chunks[i];

                    // 1. Fetch parent Planet World Matrix to position static collider in World Space
                    Matrix4x4 planetWorldMatrix = Matrix4x4.Identity;
                    if (entity.Has(Ecs.ChildOf, Ecs.Wildcard))
                    {
                        Entity parent = entity.Target(Ecs.ChildOf);
                        while (parent.IsValid())
                        {
                            if (parent.Has<PlanetComponent>() && parent.Has<TransformComponent>())
                            {
                                planetWorldMatrix = parent.Get<TransformComponent>().WorldMatrix;
                                break;
                            }
                            if (!parent.Has(Ecs.ChildOf, Ecs.Wildcard)) break;
                            parent = parent.Target(Ecs.ChildOf);
                        }
                    }

                    // Extract World Position and Orientation from Planet World Matrix
                    Matrix4x4.Decompose(planetWorldMatrix, out Vector3 scale, out Quaternion planetRotation, out Vector3 planetTranslation);

                    // 2. Generate local mesh data
                    (Vertex[] vertices, uint[] indices) = TerrainMeshGenerator.GenerateChunkMeshData(node, chunk.Resolution);

                    if (vertices == null || indices == null || indices.Length < 3 || vertices.Length == 0)
                        continue;

                    int triangleCount = indices.Length / 3;

                    // 3. Allocate exact Bepu buffer
                    pool.Take(triangleCount, out Buffer<Triangle> rawBuffer);
                    int validTriangles = 0;

                    for (int t = 0; t < triangleCount; t++)
                    {
                        uint i0 = indices[t * 3];
                        uint i1 = indices[t * 3 + 1];
                        uint i2 = indices[t * 3 + 2];

                        if (i0 >= vertices.Length || i1 >= vertices.Length || i2 >= vertices.Length)
                            continue;

                        rawBuffer[validTriangles++] = new Triangle(
                            vertices[i0].Position,
                            vertices[i2].Position,
                            vertices[i1].Position
                        );
                    }

                    if (validTriangles == 0)
                    {
                        pool.Return(ref rawBuffer);
                        continue;
                    }

                    // Slice raw pool buffer to exact valid length
                    var triangles = rawBuffer.Slice(0, validTriangles);

                    // 4. Construct Bepu Mesh
                    var meshShape = new Mesh(triangles, Vector3.One, pool);
                    TypedIndex shapeIndex = simulation.Shapes.Add(meshShape);

                    // Set rigid pose according to the parent Planet entity's current World Position
                    var staticDescription = new StaticDescription(
                        new RigidPose(planetTranslation, planetRotation),
                        shapeIndex
                    );

                    StaticHandle staticHandle = simulation.Statics.Add(staticDescription);

                    // 5. Attach handle and triangle buffer reference for cleanup on removal
                    entity.Set(new TerrainColliderComponent
                    {
                        ShapeIndex = shapeIndex,
                        StaticHandle = staticHandle,
                        TriangleBuffer = rawBuffer,
                        IsCreated = true
                    });
                }
            });
    }
}
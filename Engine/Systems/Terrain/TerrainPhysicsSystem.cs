using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;

namespace Asswipe.Engine.Systems;

public sealed class TerrainPhysicsSystem : EntitySystem
{
    // Lower resolution grid (e.g. 8x8) for physics collision generation
    private const int PhysicsGridResolution = 8;

    // Maximum distance from player/camera to instantiate Bepu static mesh colliders
    private const float ProximityDistanceThreshold = 1500.0f;

    public override void RegisterSystem(World world)
    {
        var cameraQuery = world.Query<TransformComponent, CameraComponent>();

        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainPhysicsSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                if (!world.Has<PhysicsContextComponent>()) return;

                ref var ctx = ref world.GetMut<PhysicsContextComponent>();
                var simulation = ctx.PhysicsContext.Simulation;
                var pool = ctx.PhysicsContext.BufferPool;

                // Obtain primary camera or player position for distance-based physics filtering
                Vector3 cameraPosition = Vector3.Zero;
                bool cameraFound = false;

                cameraQuery.Each((ref TransformComponent camTransform, ref CameraComponent cam) =>
                {
                    if (cam.IsActive && !cameraFound)
                    {
                        cameraPosition = camTransform.WorldMatrix.Translation;
                        cameraFound = true;
                    }
                });

                if (!cameraFound) return;

                for (int i = 0; i < it.Count(); i++)
                {
                    var entity = it.Entity(i);

                    // 1. Filter Non-Leaf Nodes
                    int childCount = 0;
                    entity.Children((Entity child) => childCount++);
                    if (childCount > 0)
                    {
                        // Despawn collider if a leaf node split into children
                        RemoveColliderIfExists(entity, simulation, pool);
                        continue;
                    }

                    // Skip if collider is already built
                    if (entity.Has<TerrainColliderComponent>())
                        continue;

                    var node = quadtrees[i];

                    // 2. Fetch Parent Planet World Matrix to determine global position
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

                    if (!entity.Has<TransformComponent>())
                    {
                        LogInfo($"Entity {entity.Id} missing TransformComponent. Skipping physics collider generation.");
                        continue;
                    }
                    // Estimate chunk center point in world space
                    Vector3 chunkWorldCenter = Vector3.Transform(entity.Get<TransformComponent>().Position, planetWorldMatrix);

                    // 3. Distance-Based Clamping: Skip generating physics colliders for distant nodes
                    if (Vector3.Distance(chunkWorldCenter, cameraPosition) > ProximityDistanceThreshold)
                        continue;

                    // 4. Generate LOW-RESOLUTION Mesh Data for Physics
                    (Vertex[] lowResVertices, uint[] lowResIndices) = TerrainMeshGenerator.GenerateChunkMeshData(node, PhysicsGridResolution);

                    if (lowResVertices == null || lowResIndices == null || lowResIndices.Length < 3 || lowResVertices.Length == 0)
                        continue;

                    int triangleCount = lowResIndices.Length / 3;

                    // 5. Allocate exact Bepu Triangle Buffer
                    pool.Take(triangleCount, out Buffer<Triangle> rawBuffer);
                    int validTriangles = 0;

                    for (int t = 0; t < triangleCount; t++)
                    {
                        uint i0 = lowResIndices[t * 3];
                        uint i1 = lowResIndices[t * 3 + 1];
                        uint i2 = lowResIndices[t * 3 + 2];

                        if (i0 >= lowResVertices.Length || i1 >= lowResVertices.Length || i2 >= lowResVertices.Length)
                            continue;

                        // Reverse winding order (i0, i2, i1) to match Bepu CCW front-face convention
                        rawBuffer[validTriangles++] = new Triangle(
                            lowResVertices[i0].Position,
                            lowResVertices[i2].Position,
                            lowResVertices[i1].Position
                        );
                    }

                    if (validTriangles == 0)
                    {
                        pool.Return(ref rawBuffer);
                        continue;
                    }

                    // Slice pool buffer to exact valid length
                    var triangles = rawBuffer.Slice(0, validTriangles);

                    // 6. Construct Bepu Mesh Shape & Static Description
                    var meshShape = new Mesh(triangles, Vector3.One, pool);
                    TypedIndex shapeIndex = simulation.Shapes.Add(meshShape);

                    var staticDescription = new StaticDescription(
                        new RigidPose(planetTranslation, planetRotation),
                        shapeIndex
                    );

                    StaticHandle staticHandle = simulation.Statics.Add(staticDescription);

                    // 7. Attach Component with Handles for Resource Management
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

    private static void RemoveColliderIfExists(Entity entity, Simulation simulation, BufferPool pool)
    {
        if (!entity.Has<TerrainColliderComponent>()) return;

        ref var collider = ref entity.GetMut<TerrainColliderComponent>();
        if (collider.IsCreated)
        {
            simulation.Statics.Remove(collider.StaticHandle);
            simulation.Shapes.Remove(collider.ShapeIndex);

            var rawBuffer = collider.TriangleBuffer;
            pool.Return(ref rawBuffer);

            entity.Remove<TerrainColliderComponent>();
        }
    }
}
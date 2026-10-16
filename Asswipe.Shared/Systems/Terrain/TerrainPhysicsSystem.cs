using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Events.Terrain;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Graphics.Buffers;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Planet;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Terrain;

public sealed class TerrainPhysicsSystem : EntitySystem
{
    [Dependency] private PlanetGenerationSystem _planet = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private CameraSystem _camera = default!;

    private const int PhysicsGridResolution = 8;
    private const float ProximityDistanceThreshold = 1500.0f;

    public override void RegisterSystem()
    {
        var simulation = _physics.Simulation;
        var pool = _physics.BufferPool;

        // -------------------------------------------------------------------------
        // 1. OBSERVERS: Handle topology state changes immediately on Split/Merge
        // -------------------------------------------------------------------------

        // When a parent node splits, clean up its collider immediately
        World.Observer<TerrainColliderComponent>("OnTerrainPhysicsSplitCleanup")
            .Event<QuadtreeSplitEvent>()
            .With(Ecs.Wildcard)
            .Each((Entity entity, ref TerrainColliderComponent _) =>
            {
                RemoveCollider(entity, simulation, pool);
                entity.Remove<TerrainColliderComponent>();
            });

        // When a parent merges back, clean up colliders on all destroyed/merged children
        World.Observer<QuadtreeComponent>("OnTerrainPhysicsMergeCleanup")
            .Event<QuadtreeMergeEvent>()
            .With(Ecs.Wildcard)
            .Each((Entity entity, ref QuadtreeComponent _) =>
            {
                // Remove parent collider if lingering, ready for leaf re-instantiation
                RemoveCollider(entity, simulation, pool);

                entity.Children((Entity child) =>
                {
                    RemoveCollider(child, simulation, pool);
                });
            });

        // Optional safety: observer for entity destruction/despawn
        World.Observer<TerrainColliderComponent>("OnTerrainColliderRemoved")
            .Event(Ecs.OnRemove)
            .Each((Entity entity, ref TerrainColliderComponent _) =>
            {
                RemoveCollider(entity, simulation, pool);
            });

        // -------------------------------------------------------------------------
        // 2. UPDATE SYSTEM: Distance-based collider creation for leaf nodes
        // -------------------------------------------------------------------------

        World.System<QuadtreeComponent, TerrainChunkComponent, TransformComponent>("TerrainPhysicsSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks, Span<TransformComponent> transforms) =>
            {
                var camera = _camera.GetCamera();
                if (camera.Item1 == Entity.Null() || camera.Item3 is not { } cameraTransform)
                    return;

                var cameraPosition = cameraTransform.WorldMatrix.GetTranslation();

                for (int i = 0; i < it.Count(); i++)
                {
                    var entity = it.Entity(i);

                    // Skip if collider already exists or node has children (non-leaf)
                    if (entity.Has<TerrainColliderComponent>()) continue;

                    // Non-leaf parents are skipped; split events handle removing existing ones
                    int childCount = 0;
                    entity.Children((Entity child) => childCount++);
                    if (childCount > 0) continue;

                    ref readonly var nodeTransform = ref transforms[i];
                    Matrix4X4<double> nodeWorldMatrix = nodeTransform.WorldMatrix;
                    Vector3D<double> nodeWorldPosition = nodeWorldMatrix.GetTranslation();

                    // Proximity check relative to camera/player
                    if (Vector3D.Distance(nodeWorldPosition, cameraPosition) > ProximityDistanceThreshold)
                        continue;

                    if (!Matrix4X4.Decompose(nodeWorldMatrix, out Vector3D<double> _, out Quaternion<double> nodeWorldRotation, out Vector3D<double> _))
                    {
                        nodeWorldRotation = Quaternion<double>.Identity;
                    }

                    // Build low-res physics mesh & add to Bepu simulation
                    ref readonly var node = ref quadtrees[i];
                    CreateColliderForEntity(entity, node, nodeWorldPosition, nodeWorldRotation, simulation, pool);
                }
            });
    }

    private void CreateColliderForEntity(
        Entity entity,
        in QuadtreeComponent node,
        Vector3D<double> worldPos,
        Quaternion<double> worldRot,
        Simulation simulation,
        BufferPool pool)
    {
        Entity planetEntity = node.PlanetEntity;
        ref readonly var planetConfig = ref planetEntity.Get<PlanetComponent>();

        uint textureWidth = planetConfig.TextureResolution;
        uint textureHeight = planetConfig.TextureResolution / 2;
        (Vertex[] vertices, uint[] indices, _) = TerrainMeshGenerator.GenerateChunkMeshData(
            node,
            PhysicsGridResolution,
            _planet.PlanetData[node.PlanetEntity],
            textureWidth,
            textureHeight,
            planetConfig.MaxElevationInMeters
        );

        if (vertices == null || indices == null || indices.Length < 3 || vertices.Length == 0)
            return;

        int triangleCount = indices.Length / 3;
        pool.Take(triangleCount, out Buffer<Triangle> rawBuffer);
        int validTriangles = 0;

        for (int t = 0; t < triangleCount; t++)
        {
            uint i0 = indices[t * 3];
            uint i1 = indices[t * 3 + 1];
            uint i2 = indices[t * 3 + 2];

            if (i0 >= vertices.Length || i1 >= vertices.Length || i2 >= vertices.Length)
                continue;

            // Bepu CCW convention (i0, i2, i1)
            rawBuffer[validTriangles++] = new Triangle(
                vertices[i0].Position,
                vertices[i2].Position,
                vertices[i1].Position
            );
        }

        if (validTriangles == 0)
        {
            pool.Return(ref rawBuffer);
            return;
        }

        var triangles = rawBuffer.Slice(0, validTriangles);
        var meshShape = new Mesh(triangles, Vector3.One, pool);
        TypedIndex shapeIndex = simulation.Shapes.Add(meshShape);

        var staticDescription = new StaticDescription(
            new RigidPose(worldPos.ToFloat(), worldRot.ToFloat()),
            shapeIndex
        );

        StaticHandle staticHandle = simulation.Statics.Add(staticDescription);

        entity.Set(new TerrainColliderComponent
        {
            ShapeIndex = shapeIndex,
            StaticHandle = staticHandle,
            TriangleBuffer = rawBuffer,
            IsCreated = true
        });
    }

    private static void RemoveCollider(Entity entity, Simulation simulation, BufferPool pool)
    {
        if (!entity.Has<TerrainColliderComponent>()) return;

        ref var collider = ref entity.GetMut<TerrainColliderComponent>();
        if (collider.IsCreated)
        {
            simulation.Statics.Remove(collider.StaticHandle);
            simulation.Shapes.Remove(collider.ShapeIndex);

            var rawBuffer = collider.TriangleBuffer;
            pool.Return(ref rawBuffer);

            collider.IsCreated = false;
            entity.Remove<TerrainColliderComponent>();
        }
    }
}
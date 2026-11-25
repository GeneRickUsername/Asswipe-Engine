using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Planet;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Terrain;
using Asswipe.Shared.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Silk.NET.Maths;

namespace Asswipe.Systems.Terrain;

public sealed class TerrainPhysicsSystem : EntitySystem
{
    [Dependency] private PlanetSystem _planet = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private CameraSystem _camera = default!;

    private const int PhysicsGridResolution = 8;
    private const float ProximityDistanceThreshold = 1500.0f;

    // Arch: Declarative query description for terrain physics nodes
    private readonly QueryDescription _terrainPhysicsQueryDesc = new QueryDescription()
        .WithAll<QuadtreeComponent, TerrainChunkComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        var simulation = _physics.Simulation;
        var pool = _physics.BufferPool;

        var camera = _camera.GetCamera();
        if (camera.Item1 == default || camera.Item3 is not { } cameraTransform)
            return;

        var cameraPosition = cameraTransform.WorldMatrix.GetTranslation();

        // -------------------------------------------------------------------------
        // 1. UPDATE SYSTEM: Distance-based collider creation & management for leaf nodes
        // -------------------------------------------------------------------------
        Core.World.Query(in _terrainPhysicsQueryDesc, (Entity entity, ref QuadtreeComponent node, ref TerrainChunkComponent chunk, ref TransformComponent nodeTransform) =>
        {
            // Skip if collider already exists
            if (entity.Has<TerrainColliderComponent>()) return;

            // Non-leaf parents are skipped; check via custom ChildrenComponent
            int childCount = 0;
            if (entity.Has<ChildrenComponent>())
            {
                ref var childrenComp = ref entity.Get<ChildrenComponent>();
                if (childrenComp.Entities != null) childCount = childrenComp.Entities.Count;
            }
            if (childCount > 0) return;

            Matrix4X4<double> nodeWorldMatrix = nodeTransform.WorldMatrix;
            Vector3D<double> nodeWorldPosition = nodeWorldMatrix.GetTranslation();

            // Proximity check relative to camera/player
            if (Vector3D.Distance(nodeWorldPosition, cameraPosition) > ProximityDistanceThreshold)
                return;

            if (!Matrix4X4.Decompose(nodeWorldMatrix, out Vector3D<double> _, out Quaternion<double> nodeWorldRotation, out Vector3D<double> _))
            {
                nodeWorldRotation = Quaternion<double>.Identity;
            }

            // Build low-res physics mesh & add to Bepu simulation
            CreateColliderForEntity(entity, node, nodeWorldPosition, nodeWorldRotation, simulation, pool);
        });
    }

    /// <summary>
    /// Event handling method to clean up physics colliders when a split or merge event occurs.
    /// Call this from your event bus or LOD system when QuadtreeSplitEvent / QuadtreeMergeEvent fire.
    /// </summary>
    [Event]
    public void HandleTopologyEvent(ref QuadtreeSplitEvent ev)
    {
        RemoveComponent<TerrainColliderComponent>(ev.Entity);
    }

    [Event]
    public void HandleTopologyEvent(ref QuadtreeMergeEvent ev)
    {
        RemoveComponent<TerrainColliderComponent>(ev.Entity);

        if (ev.Entity.Has<ChildrenComponent>())
        {
            ref var childrenComp = ref ev.Entity.Get<ChildrenComponent>();
            if (childrenComp.Entities != null)
            {
                foreach (var child in childrenComp.Entities)
                {
                    RemoveComponent<TerrainColliderComponent>(child);
                }
            }
        }
    }

    [Event]
    public void OnRemoveComponent(ref ComponentRemovedEvent ev)
    {
        if (ev.ComponentType != typeof(TerrainColliderComponent) || !ev.Entity.IsAlive() || !ev.Entity.Has<TerrainColliderComponent>())
            return;

        ref var collider = ref ev.Entity.Get<TerrainColliderComponent>();
        if (!collider.IsCreated)
            return;

        var staticHandle = collider.StaticHandle;
        var shapeIndex = collider.ShapeIndex;
        var rawBuffer = collider.TriangleBuffer;

        collider.IsCreated = false;
        collider.StaticHandle = default;
        collider.ShapeIndex = default;
        collider.TriangleBuffer = default;

        if (_physics.Simulation.Statics.StaticExists(staticHandle))
            _physics.Simulation.Statics.Remove(staticHandle);

        if (shapeIndex.Exists)
            _physics.Simulation.Shapes.Remove(shapeIndex);

        if (rawBuffer.Allocated)
            _physics.BufferPool.Return(ref rawBuffer);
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

        var colliderComponent = new TerrainColliderComponent
        {
            ShapeIndex = shapeIndex,
            StaticHandle = staticHandle,
            TriangleBuffer = rawBuffer,
            IsCreated = true
        };

        if (entity.Has<TerrainColliderComponent>())
            SetComponent(entity, colliderComponent);
        else
            AddComponent(entity, colliderComponent);
    }
}
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Extensions;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Terrain;
using Silk.NET.Maths;

namespace Asswipe.Systems.Terrain;

public sealed class TerrainLODSystem : EntitySystem
{
    [Dependency] private CameraSystem _camera = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;

    private const float SplitThreshold = 2.5f;
    private const float MergeThreshold = 2.8f; // Hysteresis padding to prevent flickering

    // Arch: Declarative query description for terrain quadtree nodes
    private readonly QueryDescription _terrainLodQueryDesc = new QueryDescription()
        .WithAll<QuadtreeComponent, TerrainChunkComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public static int CalculateMaxLODLevel(float planetRadius, int targetChunkSize)
    {
        if (targetChunkSize <= 0) return 8;

        double rootFaceSizeMeters = planetRadius * 2.0;
        if (targetChunkSize >= rootFaceSizeMeters) return 0;

        double exactLevel = Math.Log2(rootFaceSizeMeters / targetChunkSize);
        return (int)Math.Ceiling(exactLevel);
    }

    /// <summary>
    /// Obtains the world position of the parent planet entity from the quadtree node reference.
    /// </summary>
    private static Vector3D<double> GetPlanetWorldPosition(QuadtreeComponent node)
    {
        Entity planetEntity = node.PlanetEntity;

        if (planetEntity.IsAlive() && planetEntity.Has<PlanetComponent>() && planetEntity.Has<TransformComponent>())
        {
            ref readonly var planetTransform = ref planetEntity.Get<TransformComponent>();
            return planetTransform.WorldMatrix.GetTranslation();
        }

        return Vector3D<double>.Zero;
    }

    public override void Update(float deltaTime)
    {
        var camera = _camera.GetCamera();

        if (camera.Item1 == default || camera.Item3 is not { } transform)
            return;

        var cameraPosition = transform.WorldMatrix.GetTranslation();

        var splitsToApply = new List<SplitRequest>();
        var mergesToApply = new List<(Entity Parent, List<Entity> Children)>();

        Core.World.Query(in _terrainLodQueryDesc, (Entity entity, ref QuadtreeComponent node, ref TerrainChunkComponent chunk, ref TransformComponent nodeTransform) =>
        {
            int maxLODLevel = CalculateMaxLODLevel((float)node.PlanetRadius, 1024);

            if (node.Level == 0)
            {
                Vector3D<double> surfaceCenter = TerrainMeshGenerator.GetChunkCenter(node);
                if (nodeTransform.Position != surfaceCenter)
                    nodeTransform.Position = surfaceCenter;
            }

            Vector3D<double> nodeWorldPos = nodeTransform.WorldMatrix.GetTranslation();
            Vector3D<double> planetCenter = GetPlanetWorldPosition(node);

            // Horizon culling check
            Vector3D<double> camToPlanet = cameraPosition - planetCenter;
            if (camToPlanet.Length > 1e-5)
            {
                Vector3D<double> camDir = Vector3D.Normalize(camToPlanet);
                Vector3D<double> chunkDir = Vector3D.Normalize(nodeWorldPos - planetCenter);
                double dot = Vector3D.Dot(camDir, chunkDir);

                if (dot <= -0.1)
                {
                    if (!entity.Has<CulledByHorizonComponent>())
                    {
                        AddComponent(entity, new CulledByHorizonComponent());
                        if (entity.Has<RenderMeshComponent>())
                            RemoveComponent<RenderMeshComponent>(entity);
                    }
                    return;
                }
                else if (entity.Has<CulledByHorizonComponent>())
                {
                    RemoveComponent<CulledByHorizonComponent>(entity);
                    int leafCheckCount = entity.Has<ChildrenComponent>() && entity.Get<ChildrenComponent>().Entities != null
                        ? entity.Get<ChildrenComponent>().Entities.Count
                        : 0;

                    if (leafCheckCount == 0)
                    {
                        chunk.IsDirty = true;
                        SetComponent(entity, chunk);
                    }
                }
            }

            int childCount = entity.Has<ChildrenComponent>() && entity.Get<ChildrenComponent>().Entities != null
                ? entity.Get<ChildrenComponent>().Entities.Count
                : 0;
            bool isLeaf = childCount == 0;

            double distanceToCam = Vector3D.Distance(cameraPosition, nodeWorldPos);
            bool satisfiesSplitDist = distanceToCam < node.BoundingRadius * SplitThreshold;
            bool satisfiesMergeDist = distanceToCam > node.BoundingRadius * MergeThreshold;

            if (isLeaf && satisfiesSplitDist && node.Level < maxLODLevel)
            {
                splitsToApply.Add(new SplitRequest(entity, node, chunk));
            }
            else if (!isLeaf && satisfiesMergeDist)
            {
                var childEntities = entity.Get<ChildrenComponent>().Entities;
                if (childEntities != null && childEntities.Count > 0)
                {
                    bool allChildrenAreLeaves = true;
                    foreach (var child in childEntities)
                    {
                        if (child.Has<ChildrenComponent>())
                        {
                            var grandChildren = child.Get<ChildrenComponent>().Entities;
                            if (grandChildren != null && grandChildren.Count > 0)
                            {
                                allChildrenAreLeaves = false;
                                break;
                            }
                        }
                    }

                    if (allChildrenAreLeaves)
                    {
                        mergesToApply.Add((entity, childEntities.ToArray().ToList()));
                    }
                }
            }
        });

        foreach (var split in splitsToApply)
        {
            if (!Core.World.IsAlive(split.Parent)) continue;

            var node = split.ParentNode;
            var chunk = split.ParentChunk;
            float halfSize = node.Size * 0.5f;
            float quarterSize = node.Size * 0.25f;
            Vector3D<double> parentSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(node);

            Vector2[] offsets2D =
            {
        new(-quarterSize,  quarterSize),
        new( quarterSize,  quarterSize),
        new( quarterSize, -quarterSize),
        new(-quarterSize, -quarterSize)
    };

            for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
            {
                Vector2 childPos2D = node.Position + offsets2D[cornerIndex];
                var childNode = new QuadtreeComponent(
                    node.Face,
                    childPos2D,
                    halfSize,
                    node.Level + 1,
                    node.PlanetRadius,
                    node.PlanetEntity
                );

                Vector3D<double> childSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(childNode);
                Vector3D<double> localOffset = childSurfaceCenter - parentSurfaceCenter;

                Entity childEntity = SpawnEntity();
                AddComponent(childEntity, childNode);
                AddComponent(childEntity, new TransformComponent
                {
                    Position = localOffset,
                    Rotation = Quaternion.Identity,
                    Scale = Vector3.One
                });
                AddComponent(childEntity, new TerrainChunkComponent
                {
                    Resolution = chunk.Resolution,
                    IsDirty = true
                });
                _hierarchy.AttachChild(split.Parent, childEntity);
            }

            var ev = new QuadtreeSplitEvent(split.Parent);
            EventBus.Send(ref ev);
            LogInfo($"Split node at Level {node.Level}, Position {node.Position}");
        }

        // Apply queued merges
        foreach (var (parent, children) in mergesToApply)
        {
            if (!Core.World.IsAlive(parent)) continue;

            ref var parentChunk = ref parent.Get<TerrainChunkComponent>();
            parentChunk.IsDirty = true;
            SetComponent(parent, parentChunk);

            var ev = new QuadtreeMergeEvent(parent);
            EventBus.Send(ref ev);

            foreach (var child in children)
            {
                _hierarchy.DetachChild(parent, child);
                if (child.IsAlive())
                    DespawnEntity(child);
            }

            ref var parentNode = ref parent.Get<QuadtreeComponent>();
            LogInfo($"Merged node at Level {parentNode.Level}, Position {parentNode.Position}");
        }
    }

    private readonly record struct SplitRequest(Entity Parent, QuadtreeComponent ParentNode, TerrainChunkComponent ParentChunk);
}


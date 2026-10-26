using System.Numerics;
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

    private const float SplitThreshold = 2.5f;
    private const float MergeThreshold = 2.8f; // Hysteresis padding to prevent flickering

    public static int CalculateMaxLODLevel(float planetRadius, int targetChunkSize)
    {
        if (targetChunkSize <= 0) return 8;

        double rootFaceSizeMeters = planetRadius * 2.0;
        if (targetChunkSize >= rootFaceSizeMeters) return 0;

        double exactLevel = Math.Log2(rootFaceSizeMeters / targetChunkSize);
        return (int)Math.Ceiling(exactLevel);
    }

    /// <summary>
    /// Traverses up the Flecs entity parent hierarchy until it reaches an entity 
    /// containing a PlanetComponent or reaches the root entity, then returns its world position.
    /// </summary>
    private static Vector3D<double> GetPlanetWorldPosition(Entity entity, QuadtreeComponent node)
    {
        Entity current = node.PlanetEntity;

        if (current.Has<PlanetComponent>() && current.Has<TransformComponent>())
        {
            ref readonly var planetTransform = ref current.Get<TransformComponent>();
            return planetTransform.WorldMatrix.GetTranslation();
        }

        // Fallback to origin if no parent PlanetComponent transform was found
        return Vector3D<double>.Zero;
    }

    public override void RegisterSystem()
    {
        World.System<QuadtreeComponent, TerrainChunkComponent, TransformComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks, Span<TransformComponent> transforms) =>
            {
                var camera = _camera.GetCamera();

                if (camera.Item1 == Entity.Null() || camera.Item3 is not { } transform)
                    return;

                var cameraPosition = transform.WorldMatrix.GetTranslation();

                for (int i = 0; i < it.Count(); i++)
                {
                    Entity entity = it.Entity(i);
                    ref readonly var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];
                    ref var nodeTransform = ref transforms[i];

                    int maxLODLevel = CalculateMaxLODLevel((float)node.PlanetRadius, 1024);

                    if (node.Level == 0)
                    {
                        Vector3D<double> surfaceCenter = TerrainMeshGenerator.GetChunkCenter(node);
                        if (nodeTransform.Position != surfaceCenter)
                        {
                            nodeTransform.Position = surfaceCenter;
                        }
                    }

                    Vector3D<double> nodeWorldPos = nodeTransform.WorldMatrix.GetTranslation();

                    // --- GET DYNAMIC PLANET WORLD POSITION ---
                    Vector3D<double> planetCenter = GetPlanetWorldPosition(entity, node);

                    // --- HORIZON CULLING CHECK ---
                    Vector3D<double> camToPlanet = cameraPosition - planetCenter;
                    double camDistToPlanetCenter = camToPlanet.Length;

                    if (camDistToPlanetCenter > 1e-5)
                    {
                        Vector3D<double> camDir = Vector3D.Normalize(camToPlanet);
                        Vector3D<double> chunkDir = Vector3D.Normalize(nodeWorldPos - planetCenter);

                        double dot = Vector3D.Dot(camDir, chunkDir);

                        if (dot <= -0.1)
                        {
                            if (!entity.Has<CulledByHorizonComponent>())
                            {
                                entity.Add<CulledByHorizonComponent>();
                                entity.Remove<RenderMeshComponent>(); // Hide mesh rendering
                            }
                            continue; // Skip LOD split/merge processing while culled behind horizon
                        }
                        else if (entity.Has<CulledByHorizonComponent>())
                        {
                            entity.Remove<CulledByHorizonComponent>();

                            // Flag chunk dirty so mesh generator restores render component
                            int leafCheckCount = 0;
                            entity.Children((child) => { leafCheckCount++; });
                            if (leafCheckCount == 0)
                            {
                                chunk.IsDirty = true;
                            }
                        }
                    }

                    int childCount = 0;
                    entity.Children((child) => { childCount++; });
                    bool isLeaf = childCount == 0;

                    double distanceToCam = Vector3D.Distance(cameraPosition, nodeWorldPos);

                    bool satisfiesSplitDist = distanceToCam < node.BoundingRadius * SplitThreshold;
                    bool satisfiesMergeDist = distanceToCam > node.BoundingRadius * MergeThreshold;

                    // --- SPLIT LOGIC ---
                    if (isLeaf && satisfiesSplitDist && node.Level < maxLODLevel)
                    {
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

                            World.Entity()
                                .ChildOf(entity)
                                .Set(childNode)
                                .Set(new TransformComponent
                                {
                                    Position = localOffset,
                                    Rotation = Quaternion.Identity,
                                    Scale = Vector3.One
                                })
                                .Set(new TerrainChunkComponent
                                {
                                    Resolution = chunk.Resolution,
                                    IsDirty = true
                                });
                        }

                        // Notify listeners that parent has split so its render mesh can be removed
                        World.Event<QuadtreeSplitEvent>().Id(Ecs.Wildcard).Entity(entity).Emit();
                        LogInfo($"Split node at Level {node.Level}, Position {node.Position}");
                    }
                    // --- MERGE LOGIC ---
                    else if (!isLeaf && satisfiesMergeDist)
                    {
                        bool allChildrenAreLeaves = true;
                        entity.Children((child) =>
                        {
                            int grandChildCount = 0;
                            child.Children((_) => { grandChildCount++; });
                            if (grandChildCount > 0)
                            {
                                allChildrenAreLeaves = false;
                            }
                        });

                        if (allChildrenAreLeaves)
                        {
                            chunk.IsDirty = true;

                            // 1. Emit merge event so RenderSystem can clean up child GPU meshes & generate parent mesh
                            World.Event<QuadtreeMergeEvent>().Id(Ecs.Wildcard).Entity(entity).Emit();

                            // 2. Safely destroy leaf children
                            entity.Children((child) =>
                            {
                                child.Destruct();
                            });

                            LogInfo($"Merged node at Level {node.Level}, Position {node.Position}");
                        }
                    }
                }
            });
    }
}

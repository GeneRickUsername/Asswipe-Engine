using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Events.Terrain;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Engine.Systems.Terrain;

public sealed class TerrainLODSystem : EntitySystem
{
    private const int MaxLODLevel = 8;
    private const float SplitThreshold = 2.5f;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var cameraQuery = world.Query<TransformComponent, CameraComponent>();

        world.System<QuadtreeComponent, TerrainChunkComponent, TransformComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks, Span<TransformComponent> transforms) =>
            {
                Vector3D<double> cameraPosition = Vector3D<double>.Zero;
                bool cameraFound = false;

                cameraQuery.Each((ref TransformComponent camTransform, ref CameraComponent cam) =>
                {
                    if (cam.IsActive && !cameraFound)
                    {
                        cameraPosition = camTransform.WorldMatrix.GetTranslation();
                        cameraFound = true;
                    }
                });

                if (!cameraFound) return;

                for (int i = 0; i < it.Count(); i++)
                {
                    Entity entity = it.Entity(i);
                    ref readonly var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];
                    ref var nodeTransform = ref transforms[i];

                    if (node.Level == 0)
                    {
                        Vector3D<double> surfaceCenter = TerrainMeshGenerator.GetChunkCenter(node);
                        if (nodeTransform.Position != surfaceCenter)
                        {
                            nodeTransform.Position = surfaceCenter;
                        }
                    }

                    Vector3D<double> nodeWorldPos = nodeTransform.WorldMatrix.GetTranslation();

                    int childCount = 0;
                    entity.Children((Entity child) => { childCount++; });
                    bool isLeaf = childCount == 0;

                    double distanceToCam = Vector3D.Distance(cameraPosition, nodeWorldPos);
                    bool shouldSplit = distanceToCam < (node.BoundingRadius * SplitThreshold) && node.Level < MaxLODLevel;

                    // --- SPLIT LOGIC ---
                    if (shouldSplit && isLeaf)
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
                                node.PlanetRadius
                            );

                            Vector3D<double> childSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(childNode);
                            Vector3D<double> localOffset = childSurfaceCenter - parentSurfaceCenter;

                            world.Entity()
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

                        // SS14 style: Emit local split event to notify subscribers (TerrainRenderSystem, etc.)
                        world.Event<QuadtreeSplitEvent>().Entity(entity).Emit();

                        entity.Remove<TerrainColliderComponent>();
                        LogInfo($"Split node at Level {node.Level}, Position {node.Position}");
                    }
                    // --- MERGE LOGIC ---
                    else if (!shouldSplit && !isLeaf)
                    {
                        bool allChildrenAreLeaves = true;
                        entity.Children((Entity child) =>
                        {
                            int grandChildCount = 0;
                            child.Children((Entity _) => { grandChildCount++; });
                            if (grandChildCount > 0)
                            {
                                allChildrenAreLeaves = false;
                            }
                        });

                        if (allChildrenAreLeaves)
                        {
                            entity.Children((Entity child) =>
                            {
                                child.Destruct();
                            });

                            chunk.IsDirty = true;

                            // SS14 style: Emit local merge event on the parent entity
                            world.Event<QuadtreeMergeEvent>().Entity(entity).Emit();

                            LogInfo($"Merged node at Level {node.Level}, Position {node.Position}");
                        }
                    }
                }
            });
    }
}
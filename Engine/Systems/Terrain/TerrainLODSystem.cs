using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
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

        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                // 1. Get Active Camera World Position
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

                // 2. Evaluate LOD Splits & Merges
                for (int i = 0; i < it.Count(); i++)
                {
                    Entity entity = it.Entity(i);
                    ref readonly var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];

                    // Fetch the parent planet's WorldMatrix to transform node bounds to world space
                    Matrix4X4<double> planetWorldMatrix = Matrix4X4<double>.Identity;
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

                    // Transform local node center position to true world position
                    Vector3D<double> nodeWorldPos = Vector3D.Transform(node.CenterWorldPos, planetWorldMatrix);

                    var childCount = 0;
                    entity.Children((Entity child) => { childCount++; });
                    bool isLeaf = childCount == 0;

                    double distanceToCam = Vector3D.Distance(cameraPosition, nodeWorldPos);
                    bool shouldSplit = distanceToCam < (node.BoundingRadius * SplitThreshold) && node.Level < MaxLODLevel;

                    if (shouldSplit && isLeaf)
                    {
                        float halfSize = node.Size * 0.5f;
                        float quarterSize = node.Size * 0.25f;

                        // Parent node surface center (in planet space)
                        Vector3D<double> parentSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(node);

                        // Clockwise layout: 0 (Top-Left), 1 (Top-Right), 2 (Bottom-Right), 3 (Bottom-Left)
                        Vector2[] offsets2D =
                        {
                            new(-quarterSize,  quarterSize), // 0: Top-Left
                            new( quarterSize,  quarterSize), // 1: Top-Right
                            new( quarterSize, -quarterSize), // 2: Bottom-Right
                            new(-quarterSize, -quarterSize)  // 3: Bottom-Left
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

                            // Compute exact surface center for child node
                            Vector3D<double> childSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(childNode);

                            // Local displacement vector relative to the parent's surface center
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

                        entity.Remove<RenderMeshComponent>();
                        entity.Remove<TerrainColliderComponent>();
                        LogInfo($"Split node at Level {node.Level}, Position {node.Position}, Size {node.Size}");
                    }
                }
            });
    }
}
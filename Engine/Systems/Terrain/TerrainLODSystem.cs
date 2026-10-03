using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;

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

                // 2. Evaluate LOD Splits & Merges
                for (int i = 0; i < it.Count(); i++)
                {
                    Entity entity = it.Entity(i);
                    ref readonly var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];

                    // Fetch the parent planet's WorldMatrix to transform node bounds to world space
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

                    // Transform local node center position to true world position
                    Vector3 nodeWorldPos = Vector3.Transform(node.CenterWorldPos, planetWorldMatrix);

                    var childCount = 0;
                    entity.Children((Entity child) => { childCount++; });
                    bool isLeaf = childCount == 0;

                    float distanceToCam = Vector3.Distance(cameraPosition, nodeWorldPos);
                    bool shouldSplit = distanceToCam < (node.BoundingRadius * SplitThreshold) && node.Level < MaxLODLevel;

                    if (shouldSplit && isLeaf)
                    {
                        float halfSize = node.Size * 0.5f;
                        float quarterSize = node.Size * 0.25f;

                        Vector2[] offsets = new Vector2[4]
                        {
                            new(-quarterSize,  quarterSize),
                            new( quarterSize,  quarterSize),
                            new(-quarterSize, -quarterSize),
                            new( quarterSize, -quarterSize)
                        };

                        for (int c = 0; c < 4; c++)
                        {
                            Vector2 childPos = node.Position + offsets[c];

                            var childNode = new QuadtreeComponent(
                                node.Face,
                                childPos,
                                halfSize,
                                node.Level + 1,
                                node.PlanetRadius
                            );

                            world.Entity()
                                .ChildOf(entity)
                                .Set(childNode)
                                .Set(new TransformComponent
                                {
                                    Position = Vector3.Zero,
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
                    }
                    else if (!shouldSplit && !isLeaf)
                    {
                        entity.Children((Entity child) => child.Destruct());
                        chunk.IsDirty = true;
                    }
                }
            });
    }
}
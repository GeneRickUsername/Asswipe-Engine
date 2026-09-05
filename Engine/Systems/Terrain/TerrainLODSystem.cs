using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Planet;

namespace Asswipe.Engine.Systems;

public sealed class TerrainLODSystem : EntitySystem
{
    private const float PlanetRadius = 6371000f; // Example radius
    private const int MaxLODLevel = 8;
    private const float SplitThreshold = 2.5f; // Multiplier of BoundingRadius

    public override void RegisterSystem(World world)
    {
        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                // Retrieve main camera position
                Vector3 cameraPosition = world.Get<CameraComponent>().Position;

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];

                    float distanceToCam = Vector3.Distance(cameraPosition, node.CenterWorldPos);
                    bool shouldSplit = distanceToCam < (node.BoundingRadius * SplitThreshold) && node.Level < MaxLODLevel;

                    if (shouldSplit && node.IsLeaf)
                    {
                        // 1. Split Quadtree Node
                        node.Split(PlanetRadius);

                        // 2. Spawn ECS entities for child nodes
                        foreach (var childNode in node.Children!)
                        {
                            var childEntity = world.Entity();
                            childEntity.Add(childNode);
                            childEntity.Add(new TerrainChunkComponent
                            {
                                Node = childNode,
                                Resolution = chunk.Resolution,
                                IsDirty = true
                            });
                        }

                        // 3. Hide parent visual/physics when split
                        it.Entity(i).Remove<RenderMeshComponent>();
                        it.Entity(i).Remove<TerrainColliderComponent>();
                    }
                    else if (!shouldSplit && !node.IsLeaf)
                    {
                        // Merge children back into parent
                        node.Merge();
                        chunk.IsDirty = true;
                    }
                }
            });
    }
}
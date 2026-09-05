using System.Numerics;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;

namespace Asswipe.Engine.Systems.Terrain;

public sealed class TerrainLODSystem : EntitySystem
{
    private const float PlanetRadius = 6371000f;
    private const int MaxLODLevel = 8;
    private const float SplitThreshold = 2.5f;

    public override void RegisterSystem(World world)
    {
        // 1. System processes ACTIVE LEAF chunks to evaluate LOD splits
        world.System<QuadtreeComponent, TerrainChunkComponent, ActiveLeafComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((it, quadtrees, chunks, activeLeaves) =>
            {
                Vector3 cameraPosition = world.Get<CameraComponent>().Position;

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];
                    var entity = it.Entity(i);

                    float distanceToCam = Vector3.Distance(cameraPosition, node.CenterWorldPos);
                    bool shouldSplit = distanceToCam < node.BoundingRadius * SplitThreshold && node.Level < MaxLODLevel;

                    if (shouldSplit)
                    {
                        // --- SPLIT LEAF ---
                        // 1. Remove ActiveLeaf tag from parent so rendering/physics skip it
                        entity.Remove<ActiveLeafComponent>();
                        entity.Remove<RenderMeshComponent>();
                        entity.Remove<TerrainColliderComponent>();

                        // 2. Spawn 4 Child Entities using Flecs ChildOf relationship
                        float halfSize = node.Size * 0.5f;
                        float quarterSize = node.Size * 0.25f;

                        Vector2[] offsets = new Vector2[4]
                        {
                            new(-quarterSize,  quarterSize), // Top-Left
                            new( quarterSize,  quarterSize), // Top-Right
                            new(-quarterSize, -quarterSize), // Bottom-Left
                            new( quarterSize, -quarterSize)  // Bottom-Right
                        };

                        foreach (var offset in offsets)
                        {
                            var childEntity = world.Entity();

                            // Establish Flecs Parent-Child Relationship
                            childEntity.ChildOf(entity);

                            var childNode = new QuadtreeComponent(
                                node.Face,
                                node.Position + offset,
                                halfSize,
                                node.Level + 1,
                                PlanetRadius
                            );

                            childEntity.Add(childNode);
                            childEntity.Add(new TerrainChunkComponent
                            {
                                Node = childNode,
                                Resolution = chunk.Resolution,
                                IsDirty = true
                            });

                            // Mark new child as active leaf
                            childEntity.Add<ActiveLeafComponent>();
                        }
                    }
                }
            });

        // 2. System processes NON-LEAF nodes to evaluate Merging
        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainLODMergeSystem")
            .Kind(Ecs.OnUpdate)
            .Without<ActiveLeafComponent>() // Filter ONLY parent branches
            .Iter((it, quadtrees, chunks) =>
            {
                Vector3 cameraPosition = world.Get<CameraComponent>().Position;

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];
                    var entity = it.Entity(i);

                    float distanceToCam = Vector3.Distance(cameraPosition, node.CenterWorldPos);
                    bool shouldMerge = distanceToCam >= node.BoundingRadius * SplitThreshold;

                    if (shouldMerge)
                    {
                        // --- MERGE LEAF ---
                        // 1. Despawn all children entities recursively via Flecs
                        entity.Children((Entity child) =>
                        {
                            child.Destruct();
                        });

                        // 2. Restore parent back to active leaf state
                        entity.Add<ActiveLeafComponent>();
                        chunk.IsDirty = true;
                    }
                }
            });
    }
}
using System.Numerics;
using Asswipe.Engine.Components;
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
        var cameraQuery = world.Query<TransformComponent, CameraComponent>();

        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainLODSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                // Step 1: Find Active Camera Position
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

                // Step 2: Evaluate LOD Splits/Merges
                for (int i = 0; i < it.Count(); i++)
                {
                    Entity entity = it.Entity(i);
                    ref readonly var node = ref quadtrees[i];
                    ref var chunk = ref chunks[i];

                    // Check if entity is currently a leaf in Flecs hierarchy
                    var childCount = 0;
                    entity.Children((Entity child) => {
                        childCount++;
                    });
                    bool isLeaf = childCount == 0;

                    float distanceToCam = Vector3.Distance(cameraPosition, node.CenterWorldPos);
                    bool shouldSplit = distanceToCam < node.BoundingRadius * SplitThreshold && node.Level < MaxLODLevel;

                    if (shouldSplit && isLeaf)
                    {
                        // --- SPLIT: Spawn 4 Child Entities with ChildOf relationship ---
                        float halfSize = node.Size * 0.5f;
                        float quarterSize = node.Size * 0.25f;

                        Vector2[] offsets = new Vector2[4]
                        {
                            new(-quarterSize,  quarterSize), // Top-Left
                            new( quarterSize,  quarterSize), // Top-Right
                            new(-quarterSize, -quarterSize), // Bottom-Left
                            new( quarterSize, -quarterSize)  // Bottom-Right
                        };

                        for (int c = 0; c < 4; c++)
                        {
                            Vector2 childPos = node.Position + offsets[c];
                            var childNode = new QuadtreeComponent(node.Face, childPos, halfSize, node.Level + 1, PlanetRadius);

                            // Express Flecs Hierarchy relationship: ChildOf(parentEntity)
                            world.Entity()
                                .ChildOf(entity)
                                .Set(childNode)
                                .Set(new TerrainChunkComponent
                                {
                                    Resolution = chunk.Resolution,
                                    IsDirty = true
                                });
                        }

                        // Remove parent visual & physical components (keep node active as structural container)
                        entity.Remove<RenderMeshComponent>();
                        entity.Remove<TerrainColliderComponent>();
                    }
                    else if (!shouldSplit && !isLeaf)
                    {
                        // --- MERGE: Destruct all Flecs child entities recursively ---
                        entity.Children((Entity child) =>
                        {
                            child.Destruct();
                        });

                        // Re-enable parent visual representation
                        chunk.IsDirty = true;
                    }
                }
            });
    }
}
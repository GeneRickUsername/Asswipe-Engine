using System.Numerics;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Pipelines;

namespace Asswipe.Engine.Systems.Terrain;

public sealed class TerrainRenderSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var meshManager = world.Get<EngineContext>().MeshManager;

        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainRenderSystem")
            .Kind<RenderPipeline>()
            .Iter((Iter it, Span<QuadtreeComponent> quadtrees, Span<TerrainChunkComponent> chunks) =>
            {
                for (int i = 0; i < it.Count(); i++)
                {
                    ref var chunk = ref chunks[i];
                    if (!chunk.IsDirty) continue;

                    var node = quadtrees[i];

                    // 1. Generate procedural vertex positions on the sphere
                    (Vector3[] vertices, uint[] indices) = TerrainMeshGenerator.GenerateChunkMeshData(node, chunk.Resolution);

                    // 2. Upload mesh to Vulkan / GPU Mesh Manager
                    uint meshId = meshManager.UploadDynamicMesh(vertices, indices);

                    // 3. Attach RenderMeshComponent to entity
                    var entity = it.Entity(i);
                    
                    if (entity.Has<RenderMeshComponent>())
                    {
                        var oldComponent = entity.Get<RenderMeshComponent>();
                        meshManager.UnloadMesh(oldComponent.MeshId); // Safely queued for deferred disposal
                    }
                    entity.Set(new RenderMeshComponent
                    {
                        MeshId = meshId,
                    });

                    chunk.IsDirty = false;
                    LogInfo($"{entity} {meshId} {vertices.Count()} {node.PlanetRadius} {node.Size} {vertices}");
                }
            });
    }
}
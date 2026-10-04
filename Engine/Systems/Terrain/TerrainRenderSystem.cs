using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Events.Terrain;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Managers;

namespace Asswipe.Engine.Systems.Terrain;

public sealed class TerrainRenderSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        var meshManager = engine.MeshManager;

        // -------------------------------------------------------------------------
        // 1. UPDATE SYSTEM: Generate meshes for dirty leaf chunks safely
        // -------------------------------------------------------------------------
        world.System<QuadtreeComponent, TerrainChunkComponent>("TerrainRenderSystem")
            .Kind(Ecs.OnUpdate)
            .Each((Entity entity, ref QuadtreeComponent node, ref TerrainChunkComponent chunk) =>
            {
                if (!chunk.IsDirty) return;

                GenerateAndUploadMesh(meshManager, entity, node, ref chunk);
            });

        // -------------------------------------------------------------------------
        // 2. OBSERVERS: Handle split/merge cleanup events without recursion
        // -------------------------------------------------------------------------
        world.Observer<TerrainChunkComponent>("OnQuadtreeSplit")
            .Event<QuadtreeSplitEvent>()
            .With(Ecs.Wildcard)
            .Each((Entity entity, ref TerrainChunkComponent chunk) =>
            {
                chunk.IsDirty = false;
                entity.Remove<RenderMeshComponent>();
            });

        world.Observer<TerrainChunkComponent>("OnQuadtreeMerge")
            .Event<QuadtreeMergeEvent>()
            .With(Ecs.Wildcard)
            .Each((Entity entity, ref TerrainChunkComponent chunk) =>
            {
                // Mark parent chunk as dirty so the update system regenerates its mesh
                chunk.IsDirty = true;
            });
    }

    private static void GenerateAndUploadMesh(VulkanMeshManager meshManager, Entity entity, in QuadtreeComponent node, ref TerrainChunkComponent chunk)
    {
        // Generate mesh centered around node's local origin
        (Vertex[] vertices, uint[] indices, _) = TerrainMeshGenerator.GenerateChunkMeshData(node, chunk.Resolution);

        uint meshId = meshManager.UploadDynamicMesh(vertices, indices);

        // Unload old mesh if present
        if (entity.Has<RenderMeshComponent>())
        {
            var oldComponent = entity.Get<RenderMeshComponent>();
            meshManager.UnloadMesh(oldComponent.MeshId);
        }

        entity.Set(new RenderMeshComponent { MeshId = meshId });
        chunk.IsDirty = false;
    }
}
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Terrain;
using Asswipe.Systems.Planet;

namespace Asswipe.Systems.Terrain;

public sealed class TerrainRenderSystem : EntitySystem
{
    [Dependency] private PlanetSystem _planet = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override void RegisterSystem()
    {
        // -------------------------------------------------------------------------
        // 1. UPDATE SYSTEM: Generate meshes for dirty leaf chunks safely
        // -------------------------------------------------------------------------
        World.System<QuadtreeComponent, TerrainChunkComponent>("TerrainRenderSystem")
            .Kind(Ecs.OnUpdate)
            .Each((entity, ref node, ref chunk) =>
            {
                if (!chunk.IsDirty) return;

                entity.Add<RenderTerrainComponent>();
                //GenerateAndUploadMesh(entity, node, ref chunk);
            });

        // -------------------------------------------------------------------------
        // 2. OBSERVERS: Handle split/merge cleanup events without recursion
        // -------------------------------------------------------------------------
        World.Observer<TerrainChunkComponent>("OnQuadtreeSplit")
            .Event<QuadtreeSplitEvent>()
            .With(Ecs.Wildcard)
            .Each((entity, ref chunk) =>
            {
                chunk.IsDirty = false;
                entity.Remove<RenderTerrainComponent>();
                entity.Remove<RenderMeshComponent>();
            });

        World.Observer<TerrainChunkComponent>("OnQuadtreeMerge")
            .Event<QuadtreeMergeEvent>()
            .With(Ecs.Wildcard)
            .Each((entity, ref chunk) =>
            {
                // Mark parent chunk as dirty so the update system regenerates its mesh
                chunk.IsDirty = true;
            });
    }

    private void GenerateAndUploadMesh(
    Entity entity,
    in QuadtreeComponent node,
    ref TerrainChunkComponent chunk)
    {
        Entity planetEntity = node.PlanetEntity;
        ref readonly var planetConfig = ref planetEntity.Get<PlanetComponent>();

        uint textureWidth = planetConfig.TextureResolution;
        uint textureHeight = planetConfig.TextureResolution / 2;
        double maxDisplacementHeight = planetConfig.MaxElevationInMeters;

        (Vertex[] vertices, uint[] indices, _) = TerrainMeshGenerator.GenerateChunkMeshData(
            node,
            chunk.Resolution,
            _planet.PlanetData[node.PlanetEntity],
            textureWidth,
            textureHeight,
            maxDisplacementHeight
        );

        uint meshId = _mesh.UploadDynamicMesh(vertices, indices);

        if (entity.Has<RenderMeshComponent>())
        {
            var oldComponent = entity.Get<RenderMeshComponent>();
            _mesh.UnloadMesh(oldComponent.MeshId);
        }

        entity.Set(new RenderMeshComponent { MeshId = meshId });
        chunk.IsDirty = false;
    }
}

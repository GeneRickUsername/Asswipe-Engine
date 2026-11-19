using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Planet;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Terrain;

namespace Asswipe.Systems.Terrain;

public sealed partial class TerrainRenderSystem : EntitySystem
{
    [Dependency] private PlanetSystem _planet = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;

    // Arch: Declarative query for dirty terrain render chunks
    private readonly QueryDescription _terrainRenderQueryDesc = new QueryDescription()
        .WithAll<QuadtreeComponent, TerrainChunkComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem() { }

    // -------------------------------------------------------------------------
    // 1. UPDATE SYSTEM: Generate meshes for dirty leaf chunks safely
    // -------------------------------------------------------------------------
    public override void Update(float deltaTime)
    {
        Core.World.Query(in _terrainRenderQueryDesc, (Entity entity, ref QuadtreeComponent node, ref TerrainChunkComponent chunk) =>
        {
            if (!chunk.IsDirty) return;

            // Ensure RenderTerrainComponent is present
            if (!Core.World.Has<RenderTerrainComponent>(entity))
            {
                Core.World.Add(entity, new RenderTerrainComponent());
            }

            // GenerateAndUploadMesh(entity, ref node, ref chunk);
        });
    }

    // -------------------------------------------------------------------------
    // 2. OBSERVERS: Handle split/merge cleanup events without recursion
    // -------------------------------------------------------------------------
    [Event]
    public void OnQuadtreeSplit(ref QuadtreeSplitEvent ev)
    {
        if (!ev.Entity.Has<TerrainChunkComponent>())
            return;

        Entity entity = ev.Entity;

        ref var chunk = ref Core.World.Get<TerrainChunkComponent>(entity);
        chunk.IsDirty = false;
        SetComponent(entity, chunk);

        if (entity.Has<RenderTerrainComponent>())
            RemoveComponent<RenderTerrainComponent>(entity);

        if (entity.Has<RenderMeshComponent>())
            RemoveComponent<RenderMeshComponent>(entity);
    }

    [Event]
    public void OnQuadtreeMerge(ref QuadtreeMergeEvent ev)
    {
        if (!ev.Entity.Has<TerrainChunkComponent>())
            return;

        ref var chunk = ref ev.Entity.Get<TerrainChunkComponent>();
        chunk.IsDirty = true;
        SetComponent(ev.Entity, chunk);
    }

    private void GenerateAndUploadMesh(
        Entity entity,
        ref QuadtreeComponent node,
        ref TerrainChunkComponent chunk)
    {
        Entity planetEntity = node.PlanetEntity;
        ref readonly var planetConfig = ref planetEntity.Get<PlanetComponent>();

        uint textureWidth = planetConfig.TextureResolution;
        uint textureHeight = planetConfig.TextureResolution / 2;

        // --- Mesh generation logic placeholders ---
        // var (vertices, indices) = ...;
        // uint meshId = _mesh.UploadDynamicMesh(vertices, indices);

        // if (Core.World.Has<RenderMeshComponent>(entity))
        // {
        //     var oldComponent = Core.World.Get<RenderMeshComponent>(entity);
        //     _mesh.UnloadMesh(oldComponent.MeshId);
        //     SetComponent(entity, new RenderMeshComponent { MeshId = meshId });
        // }
        // else
        // {
        //     Core.World.Add(entity, new RenderMeshComponent { MeshId = meshId });
        // }

        chunk.IsDirty = false;
        SetComponent(entity, chunk);
    }
}
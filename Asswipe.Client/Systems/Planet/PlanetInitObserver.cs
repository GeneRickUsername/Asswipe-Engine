using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems.Planet;

public sealed partial class PlanetInitObserver : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;

    public override void RegisterSystem() { }

    [Event]
    public void OnPlanetInitialized(ref ComponentAddedEvent ev)
    {
        if (!ev.Entity.TryGet<PlanetComponent>(out var planet) || ev.ComponentType != typeof(PlanetComponent))
            return;

        InitializePlanet(ev.Entity, ref planet);
    }

    public void InitializePlanet(Entity planetEntity, ref PlanetComponent planet)
    {
        if (planetEntity == default || !Core.World.IsAlive(planetEntity)) return;

        CubeFace[] faces = Enum.GetValues<CubeFace>();

        // 1. Generate base mesh and upload to GPU
        var (vertices, indices) = TerrainMeshGenerator.GenerateBaseGrid(planet.ChunkResolution);
        planet.MeshId = _mesh.UploadDynamicMesh(vertices, indices);

        // 2. Spawn the 6 cube face root nodes and parent them
        if (planetEntity.Has<ChildrenComponent>())
        {
            foreach (var child in planetEntity.Get<ChildrenComponent>().Entities.ToArray())
            {
                DespawnEntity(child);
            }
        }
        for (int i = 0; i < faces.Length; i++)
        {
            CubeFace face = faces[i];

            var rootNode = new QuadtreeComponent(
                face: face,
                position: Vector2.Zero,
                size: 2.0f,
                level: 0,
                planetRadius: planet.Radius,
                planetEntity: planetEntity
            );

            Vector3D<double> rootSurfaceCenter = TerrainMeshGenerator.GetChunkCenter(rootNode);

            Entity faceRootEntity = SpawnEntity();
            AddComponent(faceRootEntity, rootNode);
            AddComponent(faceRootEntity,
                new TransformComponent
                {
                    Position = rootSurfaceCenter,
                    Rotation = Quaternion.Identity,
                    Scale = Vector3.One
                });
            AddComponent(faceRootEntity,
                new TerrainChunkComponent
                {
                    Resolution = planet.ChunkResolution,
                    IsDirty = true
                });
            _hierarchy.AttachChild(planetEntity, faceRootEntity);
        }

        SetComponent(planetEntity, planet);
        LogInfo($"Initialized planet entity #{planetEntity.Id} with {faces.Length} face roots and mesh ID {planet.MeshId}.");
    }

    public override void Update(float deltaTime) { }
}
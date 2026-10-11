using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Managers;
using Silk.NET.Maths;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetInitObserver : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.Observer<PlanetComponent>("OnPlanetAdded")
            .Event(Ecs.OnAdd)
            .Each((Entity planetEntity, ref PlanetComponent planet) =>
            {
                CubeFace[] faces = Enum.GetValues<CubeFace>();

                var (vertices, indices) = TerrainMeshGenerator.GenerateBaseGrid(planet.ChunkResolution);
                planet.MeshId = _mesh.UploadDynamicMesh(vertices, indices);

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

                    world.Entity()
                        .ChildOf(planetEntity)
                        .Set(rootNode)
                        .Set(new TransformComponent
                        {
                            Position = rootSurfaceCenter,
                            Rotation = Quaternion.Identity,
                            Scale = Vector3.One
                        })
                        .Set(new TerrainChunkComponent
                        {
                            Resolution = planet.ChunkResolution,
                            IsDirty = true
                        });
                }
            });
    }
}
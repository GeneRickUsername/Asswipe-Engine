using System.Numerics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Extensions;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems.Planet;

public sealed class PlanetInitObserver : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override void RegisterSystem()
    {
        World.Observer<PlanetComponent>("OnPlanetAdded")
            .Event(Ecs.OnAdd)
            .Each((planetEntity, ref planet) =>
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

                    World.Entity()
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

using System.Numerics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Extensions;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetInitObserver : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        world.Observer<PlanetComponent>("OnPlanetAdded")
            .Event(Ecs.OnAdd)
            .Each((Entity planetEntity, ref PlanetComponent planet) =>
            {
                CubeFace[] faces = Enum.GetValues<CubeFace>();

                for (int i = 0; i < faces.Length; i++)
                {
                    CubeFace face = faces[i];

                    // Root face quadtree node setup
                    var rootNode = new QuadtreeComponent(
                        face: face,
                        position: Vector2.Zero, // UV center [0,0]
                        size: 2.0f,            // Full extent from [-1,1]
                        level: 0,
                        planetRadius: planet.Radius
                    );

                    // Create root face chunk entity as a child of the planet entity
                    world.Entity()
                        .ChildOf(planetEntity)
                        .Set(rootNode)
                        .Set(new TerrainChunkComponent
                        {
                            Resolution = planet.ChunkResolution,
                            IsDirty = true
                        });
                }
            });
    }
}
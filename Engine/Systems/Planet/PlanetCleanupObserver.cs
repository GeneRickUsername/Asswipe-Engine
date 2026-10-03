using Asswipe.Engine.Components.Planet;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetCleanupObserver : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.Observer<PlanetComponent>("OnPlanetRemoved")
            .Event(Ecs.OnRemove)
            .Each((Entity planetEntity, ref PlanetComponent planet) =>
            {
                // Recursively destruct all 6 face roots (and their LOD children)
                planetEntity.Children((Entity child) =>
                {
                    child.Destruct();
                });
            });
    }
}
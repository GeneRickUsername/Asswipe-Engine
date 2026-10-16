using Asswipe.Client.Components.Planet;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems.Planet;

public sealed class PlanetCleanupObserver : EntitySystem
{
    public override void RegisterSystem()
    {
        World.Observer<PlanetComponent>("OnPlanetRemoved")
            .Event(Ecs.OnRemove)
            .Each((planetEntity, ref planet) =>
            {
                // Recursively destruct all 6 face roots (and their LOD children)
                planetEntity.Children((child) =>
                {
                    child.Destruct();
                });
            });
    }
}

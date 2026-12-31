using Arch.Core.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>Clears chassis impact impulse buffers after each physics step (armor/hull damage uses continuous HullCage raycasts).</summary>
public sealed class CarHullSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarSpaceSystem _cars = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -197;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        Core.World.Query(in Cars, (Entity e) =>
        {
            if (_ships.Decides(e) && _cars.BuildOf(e) is { } build)
                build.Body.Struck.Clear();
        });
    }
}

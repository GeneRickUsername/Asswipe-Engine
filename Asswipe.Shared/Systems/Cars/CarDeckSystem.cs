using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Systems.Blocks;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Only who sits in a car or is over its blocks is aboard. Whoever it runs into stays in the space around it: in its own there is no
/// ground, and they would fall through.
/// </summary>
public sealed class CarDeckSystem : EntitySystem
{
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    [Event]
    public void OnCarries(Entity<CarComponent> car, ref ShipCarriesEvent ev)
    {
        if (ev.Cancelled || ev.Who.Has<SeatedComponent>() || ev.Who.Has<HeldInPlaceComponent>() || _cars.BuildOf(car.Owner) is not { } build) return;
        var stands = car.Owner.Get<CarComponent>().Grid;
        var (blocks, rules) = (stands.Get<BlockGridComponent>().Grid, _tanks.Rules);
        var feet = BlockGridSystem.ToGrid(stands.Get<TransformComponent>(), ev.Feet);
        ev.Cancelled = !(ev.Aboard ? CarLayout.Carries(blocks, feet, rules.Edge)
            : Lies(ev.Who) ? build.Layout.Tops(feet, rules.LieGive) : CarLayout.Carries(blocks, feet, 0f));
    }

    private static bool Lies(Entity who) =>
        who.Has<RagdollComponent>() && who.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp || who.Has<HitReactionComponent>() && who.Get<HitReactionComponent>().KnockedDown;
}

using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>Determines whether a character standing or lying on a moving continuous craft stays aboard its space.</summary>
public sealed class CarDeckSystem : EntitySystem
{
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    [Event]
    public void OnCarries(Entity<CarComponent> car, ref ShipCarriesEvent ev)
    {
        if (ev.Cancelled || ev.Who.Has<SeatedComponent>() || ev.Who.Has<HeldInPlaceComponent>() || _cars.BuildOf(car.Owner) is not { } build) return;
        var stands = car.Owner.Get<CarComponent>().Grid;
        if (!stands.IsAlive() || !stands.Has<TransformComponent>()) { ev.Cancelled = true; return; }
        var rules = _tanks.Rules;
        var t = stands.Get<TransformComponent>();
        var feet = Vector3.Transform((ev.Feet - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        ev.Cancelled = !(ev.Aboard ? build.Layout.Carries(feet, rules.Edge)
            : Lies(ev.Who) ? build.Layout.Tops(feet, rules.LieGive) : build.Layout.Carries(feet, 0f));
    }

    private static bool Lies(Entity who) =>
        (who.Has<RagdollComponent>() && who.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
        || (who.Has<HitReactionComponent>() && who.Get<HitReactionComponent>().KnockedDown);
}

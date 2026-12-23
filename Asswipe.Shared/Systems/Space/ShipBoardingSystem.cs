using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Takes whoever steps into a ship's box aboard, and whoever leaves it back into the space around it. They keep the speed they
/// really have: someone who steps off a ship at 20 m/s does 20 m/s. Client and server do the same with the same numbers.
/// </summary>
public sealed class ShipBoardingSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly List<(Entity Who, int To)> _crossing = [];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -68; // right after wormholes, for the same reason

    public override void Update(float deltaTime)
    {
        if (!_ships.Slots.Any()) return;
        _crossing.Clear();
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent transform) =>
        {
            // The server moves the others.
            if (!Core.IsServer && e.Has<ReplicatedTag>() && !e.Has<PredictedLocallyComponent>()) return;
            var center = transform.Position + (CombatMovementSystem.UpOf(e) * _gravity.Rules.CenterHeight).ToDouble();
            int to = _ships.Aboard(transform.Position, center);
            if (to != _spaces.SlotAt(transform.Position)) _crossing.Add((e, to));
        });
        foreach (var (who, to) in _crossing) Cross(who, to);
    }

    private void Cross(Entity who, int to)
    {
        var from = who.Get<TransformComponent>().Position;
        int slot = _spaces.SlotAt(from);
        if (!_ships.Between(slot, to, out var pose)) return;
        var there = pose.Of(from);
        Vector3 turned = _ships.Around(to) == slot
            ? -Vector3.Transform(_ships.VelocityAt(to, there), pose.TurnFloat) // aboard
            : _ships.VelocityAt(slot, from);
        _spaces.Cross(who, there, pose.TurnFloat, turned);
    }
}

using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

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
    private readonly List<(Entity Who, int Ship)> _asked = [];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -68; // right after wormholes, for the same reason

    public override void Update(float deltaTime)
    {
        if (!_ships.Slots.Any()) return;
        _crossing.Clear();
        _asked.Clear();
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent transform) =>
        {
            // The server moves the others.
            if (!Core.IsServer && e.Has<ReplicatedTag>() && !e.Has<PredictedLocallyComponent>()) return;
            var center = transform.Position + (CombatMovementSystem.UpOf(e) * _gravity.Rules.CenterHeight).ToDouble();
            int to = _ships.Aboard(transform.Position, center);
            int here = _spaces.SlotAt(transform.Position);
            if (to != here && _ships.Around(here) == to) _crossing.Add((e, to));
            else if (_ships.HullOf(to) != null) _asked.Add((e, to));
            else if (to != here) _crossing.Add((e, to));
        });
        foreach (var (who, ship) in _asked)
        {
            var at = who.Get<TransformComponent>().Position;
            int here = _spaces.SlotAt(at);
            if (!Carries(ship, who, at, here)) { if (here == ship) _crossing.Add((who, _ships.Around(ship))); }
            else if (here != ship) _crossing.Add((who, ship));
        }
        foreach (var (who, to) in _crossing) Cross(who, to);
    }

    /// <summary>Being in its box may not be enough.</summary>
    private bool Carries(int ship, Entity who, in Vector3D<double> at, int here)
    {
        if (_spaces.EntityOf(ship) is var e && e == Entity.Null || !_ships.Between(here, ship, out var pose)) return true;
        var ev = new ShipCarriesEvent(who, pose.Of(at), here == ship);
        EventBus.Raise(e, ref ev);
        return !ev.Cancelled;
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
        var spin = _ships.Around(to) == slot
            ? -(_ships.MotionOf(to)?.Turning ?? Vector3.Zero)
            : Vector3.Transform(_ships.MotionOf(slot)?.Turning ?? Vector3.Zero, pose.TurnFloat);
        _spaces.Cross(who, there, pose.TurnFloat, turned, spin);
    }
}

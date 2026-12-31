using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Server.Systems;

/// <summary>Choose a single visible simulator, preferring a player aboard. Reclaim stale cars before Drive.</summary>
public sealed class CarSimulationSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent, SpaceComponent>();
    private readonly List<ClientSession> _near = [];
    private double Now => Core.NetworkMessageManager.Clock.Now.TotalSeconds;
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -197;

    public override void Update(float deltaTime)
    {
        _near.Clear();
        foreach (var session in _net.ActiveSessions)
            if (session.PlayerEntity.IsAlive() && session.PlayerEntity.Has<TransformComponent>() && session.PlayerEntity.Has<NetworkIdComponent>())
                _near.Add(session);
        double now = Now;
        Core.World.Query(in Cars, (Entity e) =>
        {
            if (!e.Has<NetworkIdComponent>()) return;
            ref var car = ref e.Get<CarComponent>();
            ref var state = ref e.Get<CarStateComponent>();
            var ship = e.Get<ShipComponent>();
            int slot = e.Get<SpaceComponent>().Slot;
            uint id = e.Get<NetworkIdComponent>().NetId.Id, chosen = 0;
            if (car.Solver != 0 && (state.Around != ship.Around ||
                (state.Sequence == 0 ? now - state.OfferedAt > 1 : now - state.ReceivedAt > 0.25)))
                state.RetryAt = now + 1;
            double best = ShipSystem.SimulationRange * ShipSystem.SimulationRange;
            if (now >= state.RetryAt && !car.Sleeping)
            foreach (var session in _near)
            {
                if (!session.VisibleEntities.Contains(id)) continue;
                var player = session.PlayerEntity;
                uint owner = player.Get<NetworkIdComponent>().NetId.Id;
                double score = _ships.DistanceSquared(_spaces.SlotOf(player), player.Get<TransformComponent>().Position, slot, ship);
                if (score > ShipSystem.SimulationRange * ShipSystem.SimulationRange) continue;
                if (owner == car.Solver) score = score < 0 ? -2 : score * 0.8;
                if (score < best) (chosen, best) = (owner, score);
            }
            if (chosen == car.Solver) return;
            car.Solver = chosen;
            car.Lease++;
            state.Around = ship.Around;
            state.Sequence = 0;
            state.OfferedAt = now;
            DirtyReliable<CarComponent>(e);
            _ships.Write(e, ship.Motion, reliable: true);
        });
    }

    public void Receive(ClientSession session, CarMotionMessage report)
    {
        var player = session.PlayerEntity;
        if (!player.IsAlive() || !player.Has<NetworkIdComponent>() || !session.VisibleEntities.Contains(report.Car) ||
            !Core.NetworkEntityRegistry.TryGetEntity(new(report.Car), out var e) || !e.IsAlive() ||
            !e.Has<CarStateComponent>() || !e.Has<CarComponent>() || !e.Has<ShipComponent>()) return;
        ref var car = ref e.Get<CarComponent>();
        ref var state = ref e.Get<CarStateComponent>();
        var ship = e.Get<ShipComponent>();
        if (!player.Has<TransformComponent>() || !e.Has<SpaceComponent>() ||
            !(_ships.DistanceSquared(_spaces.SlotOf(player), player.Get<TransformComponent>().Position, e.Get<SpaceComponent>().Slot, ship)
              <= ShipSystem.SimulationRange * ShipSystem.SimulationRange)) return;
        if (car.Sleeping || car.Solver == 0 || car.Solver != player.Get<NetworkIdComponent>().NetId.Id ||
            car.Lease != report.Lease || report.Sequence <= state.Sequence || state.Around != ship.Around) return;
        double now = Now;
        if (state.Sequence != 0 && now - state.ReceivedAt < 1.0 / 60.0 && !report.Impact) return;
        double elapsed = state.Sequence == 0 ? 0.25 : Math.Clamp(now - state.ReceivedAt, 0.02, 0.25);
        var m = report.Motion;
        var q = m.Rotation;
        double norm = q.X*q.X + q.Y*q.Y + q.Z*q.Z + q.W*q.W;
        // Reject nonfinite data and discontinuities. Resolve impacts locally for block and bolt damage.
        if (report.Impact || !(norm is > 0.99 and < 1.01 && report.Slip is >= 0 and <= 1 &&
            m.Velocity.Length < 250 && m.Turning.Length() < 20 && m.Push.Length() < 2000 &&
            (m.Position - ship.Position).Length < 0.15 + (ship.Velocity.Length + 4) * elapsed &&
            (m.Velocity - ship.Velocity).Length < 2 + 100 * elapsed))
        {
            state.RetryAt = now + 0.5;
            state.Sequence = 0;
            return;
        }
        if (now < state.RetryAt) return;
        (state.Sequence, state.ReceivedAt, state.Grounded, state.Coupled) = (report.Sequence, now, report.Grounded, report.Coupled);
        car.Slip = report.Slip;
        _ships.Keep(e, m with { Rotation = Quaternion<double>.Normalize(q), Fall = ship.Fall, Held = ship.Held });
    }
}

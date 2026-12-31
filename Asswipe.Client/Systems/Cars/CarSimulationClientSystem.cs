using Asswipe.Shared.Components;
using Asswipe.Shared.Systems.Space;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Cars;
using LiteNetLib;

namespace Asswipe.Client.Systems.Cars;

/// <summary>Run the same contact solver as offline, only for cars assigned to this player.</summary>
public sealed class CarSimulationClientSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private CarDriveSystem _drive = default!;
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarFixtureSystem _fixtures = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, ReplicatedTag, NetworkIdComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent, ReplicatedTag>();
    private readonly Dictionary<Entity, Prediction> _predictions = [];
    private readonly List<Entity> _removed = [];
    private sealed class Prediction
    {
        public uint Lease, Sequence;
        public ShipComponent Ship;
        public float Elapsed;
        public bool Active;
    }

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -196;

    public override void Update(float deltaTime)
    {
        if (!_network.IsConnected) { _predictions.Clear(); return; }
        if (_network.Connection.ServerPeer is not { } peer || Core.WorldQuery is not ShipWorldQuery world || deltaTime <= 0) return;
        uint local = 0;
        Entity player = Entity.Null;
        Core.World.Query(in Players, (Entity e) =>
        {
            if (e.Get<CombatMovementComponent>().PlayerControlled && e.Has<TransformComponent>()) (local, player) = (e.Get<NetworkIdComponent>().NetId.Id, e);
        });
        foreach (var p in _predictions.Values) p.Active = false;
        int here = local == 0 ? -1 : _spaces.SlotOf(player);
        var position = local == 0 ? default : player.Get<TransformComponent>().Position;
        if (local != 0) Core.World.Query(in Cars, (Entity e) =>
        {
            var car = e.Get<CarComponent>();
            if (car.Solver != local || car.Sleeping || !e.Has<NetworkIdComponent>()) return;
            var server = e.Get<ShipComponent>();
            int slot = e.Get<SpaceComponent>().Slot;
            if (!(_ships.DistanceSquared(here, position, slot, server)
                <= ShipSystem.SimulationRange * ShipSystem.SimulationRange) || _cars.BuildOf(e) is not { } build) return;
            if (!_predictions.TryGetValue(e, out var p) || p.Lease != car.Lease || p.Ship.Around != server.Around)
                _predictions[e] = p = new Prediction { Lease = car.Lease, Ship = server };
            p.Active = true;
            if ((p.Ship.Position - server.Position).Length > 1 + server.Velocity.Length * 0.25) p.Ship = server;

            _fixtures.Predict(slot, car.Grid, build);
            float dt = Math.Min(deltaTime, 0.05f);
            p.Ship.Motion = _drive.Step(world, slot, p.Ship, build, server.Fall,
                new(car.SteeringInput, car.SignedGas, car.Brake, car.Powered), car.DriveTorque, dt);
            p.Elapsed += dt;
            bool impact = build.Body.Struck.Count > 0 || build.Body.Fixtures.Any(f => f.Pushed.LengthSquared() > 0);
            bool slow = p.Ship.Velocity.LengthSquared < 0.01 && p.Ship.Turning.LengthSquared() < 0.01f && car.SignedGas == 0;
            // Stay below the server's 250 ms timeout during settling. Sleeping ends the lease.
            if (!impact && p.Sequence != 0 && p.Elapsed < (slow ? 0.1f : 1f / 30f)) return;
            p.Elapsed = 0;
            Core.NetworkMessageManager.SendMessage(peer, new CarMotionMessage
            {
                Car = e.Get<NetworkIdComponent>().NetId.Id, Lease = car.Lease, Sequence = ++p.Sequence,
                Motion = p.Ship.Motion, Slip = build.Body.Slides, Grounded = build.Body.Touches && !build.Body.Gear.Floats,
                Coupled = build.Body.Pulling > 0, Impact = impact
            }, DeliveryMethod.Unreliable);
        });
        _removed.Clear();
        foreach (var (e, p) in _predictions) if (!p.Active) _removed.Add(e);
        foreach (var e in _removed) _predictions.Remove(e);
    }
}

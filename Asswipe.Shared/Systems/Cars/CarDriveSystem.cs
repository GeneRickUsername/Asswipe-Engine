using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Drives cars: reads what their consoles ask for, runs the engine, moves the car, and tells the consoles how it is doing. Everyone
/// else goes on from the last report, as with any ship. Runs right before <see cref="ShipSystem"/>.
/// </summary>
public sealed partial class CarDriveSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private WormholeCarSystem _wormholes = default!;
    [Dependency] private SeaSystem _sea = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent, SpaceComponent>();
    private static readonly QueryDescription Plugs = new QueryDescription().WithAll<CarPlugComponent, MachineIndicatorComponent>();

    /// <summary>Higher over the sea than this (m, and its waves), nothing hovers on it.</summary>
    private const float NearSea = 8f;

    private readonly Dictionary<Entity, List<Entity>> _fuel = new();
    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<int, CarInput> _asked = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -196;

    // A client with collision geometry can supply a local Bepu scene. Headless
    // simulation and geometry that is still streaming use the analytic probes.
    public Func<int, ShipComponent, CarSpaceSystem.Build, float, CarBody.Contacts?>? PrepareContacts { get; set; }

    private CarRulesPrototype Rules => _tanks.Rules;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Cars, (Entity e) => { if (_ships.Decides(e)) _scratch.Add(e); });
        if (_scratch.Count == 0) { _fuel.Clear(); return; }
        if (_fuel.Count > _scratch.Count * 2) _fuel.Clear();
        foreach (var car in _scratch)
        {
            var grid = car.Get<CarComponent>().Grid;
            if (!_fuel.ContainsKey(grid)) _fuel.Add(grid, []);
        }
        _tanks.Gather(_fuel);
        Listen();
        _impacts.Clear();
        foreach (var car in _scratch) Drive(car, deltaTime);
        ResolveImpacts();
        Tell();
    }

    private static bool Fitted(in MachineIndicatorComponent plug) => plug.Machine != Entity.Null && SkeletonHierarchy.IsAlive(plug.Machine) && !CarFixtureSystem.Loose(plug.Machine);

    /// <summary>What the boards of the consoles on each car ask for.</summary>
    private void Listen()
    {
        _asked.Clear();
        var rules = Rules;
        Core.World.Query(in Plugs, (ref CarPlugComponent plug, ref MachineIndicatorComponent fitted) =>
        {
            if (!Fitted(fitted) || !fitted.Machine.Has<BoardComponent>() || fitted.Machine.Get<BoardComponent>().Logic is not { } logic) return;
            var hooks = plug;
            float On(string net) => hooks.On(net) is { Length: > 0 } hook ? logic.Level(hook) : 0f;
            float Share(string net) => Math.Clamp(On(net) / rules.Full, -1f, 1f);
            int slot = _spaces.SlotOf(fitted.Machine);
            var before = _asked.GetValueOrDefault(slot);
            float steer = Share(plug.Steer);
            _asked[slot] = new CarInput(MathF.Abs(steer) > MathF.Abs(before.Steer) ? steer : before.Steer, MathF.Max(before.Gas, Share(plug.Gas)), MathF.Max(before.Brake, Share(plug.Brake)),
                before.Start || On(plug.Start) >= rules.On, before.Reverse || On(plug.Reverse) >= rules.On);
        });
    }

    private void Drive(Entity e, float dt)
    {
        if (_cars.BuildOf(e) is not { } build) return;
        var ship = e.Get<ShipComponent>();
        ref var state = ref e.Get<CarStateComponent>();
        // Start moved the grid into its own space this PrePhysics. Bepu still has
        // its old statics until Physics, so a wheel could push against its own frame.
        if (state.AwaitingColliders) { state.AwaitingColliders = false; return; }
        int slot = e.Get<SpaceComponent>().Slot;
        ref var car = ref e.Get<CarComponent>();
        var grid = car.Grid;
        bool remote = Core.IsServer && car.Solver != 0 && state.Sequence != 0 && state.Around == ship.Around;
        var (now, input) = (ship.Motion, _asked.GetValueOrDefault(slot));
        if (build.Layout.Engines == 0) input = input with { Start = false };

        var middle = _spaces.Map.Middle(ship.Around) + now.Position;
        Vector3 fall = _gravity.Field.On(ship.Around, middle) * TurningFrame.Gravity;
        float speed = CarBody.SpeedOf(now, build.Layout.Forward);
        bool fuel = build.Layout.Engines > 0 && _tanks.FuelIn(_fuel[grid]).Litres > 0.0;
        state.Engine = state.Engine.Step(Rules, input, fuel, speed / Rules.WheelRadius * 60f / MathF.Tau, remote ? state.Coupled : build.Body.Pulling > 0, dt, out float torque, out float burnt);
        if (burnt > 0f) _tanks.Burn(_fuel[grid], burnt);

        // Nobody has to hold the brake of a car that is off.
        float brake = state.Engine.Running ? input.Brake : MathF.Max(input.Brake, input.Start ? 0f : 0.3f);
        var next = now;
        var asks = new CarAsks(input.Steer, input.Reverse ? -input.Gas : input.Gas, brake, state.Engine.Running);
        var gear = build.Body.Gear;
        bool rested = state.Still >= Rules.RestAfter;
        bool busy = gear.Busy(asks, remote) || torque != 0f || asks.Powered && input.Gas != 0f;
        // Spread support checks over the interval, even for cars started on the same tick.
        float phase = (slot * 0.61803399f % 1f) * Rules.RestAfter;
        float elapsed = state.Still + phase;
        bool parked = rested && !busy && now.Velocity.LengthSquared == 0 && now.Turning == Vector3.Zero
            && car.Brake == brake && car.Powered == asks.Powered;
        bool waits = parked && elapsed % Rules.RestAfter + dt < Rules.RestAfter;
        if (!waits && remote)
        {
            gear.AdvanceLift(asks, dt);
            next = now.After(dt) with { Fall = fall };
        }
        else if (!waits && Core.WorldQuery is ShipWorldQuery world)
        {
            // Recheck the suspension without creating a fresh scene for a parked car.
            next = Step(world, slot, ship, build, fall, asks, torque, dt, parked && !build.Body.HullContact);
            foreach (var reaction in build.Body.Reactions)
                _impacts.Add((e, middle, reaction));
        }

        // A loaded chassis can lean on its springs even on flat ground. With no brake,
        // measure whether it actually rolls instead of comparing its up axis to gravity.
        bool supported = remote ? state.Grounded : build.Body.Touches && !gear.Floats;
        float limit = Rules.RestSpeed;
        if (brake <= 0f && gear.Lift <= 0f) limit *= 0.2f;
        bool still = waits || !busy && supported && next.Velocity.LengthSquared < limit * limit
            && next.Turning.LengthSquared() < Rules.RestSpeed * Rules.RestSpeed;
        state.Still = still ? state.Still + dt : 0f;
        bool rests = state.Still >= Rules.RestAfter;
        if (rests) next = now with { Velocity = default, Turning = default, Fall = fall, Push = Vector3.Transform(-fall, Quaternion.Conjugate(now.Rotation.ToFloat())) };

        var before = car;
        (car.SteeringInput, car.SignedGas, car.DriveTorque, car.Powered, car.Sleeping) = (asks.Steer, asks.Gas, torque, asks.Powered, rests);
        (car.Steer, car.Speed) = (CarBody.SteerAngle(Rules, input.Steer, speed), rests ? 0f : CarBody.SpeedOf(next, build.Layout.Forward));
        (car.Revs, car.Gas) = (state.Engine.Running || state.Engine.Started > 0f ? state.Engine.Revs : 0f, input.Gas);
        (car.Brake, car.Slip) = (brake, waits || rests ? 0f : remote ? car.Slip : build.Body.Slides);

        state.Reported += dt;
        bool settling = still && !rests;
        float interval = settling ? MathF.Max(0.1f, Rules.Report) : Rules.Report;
        bool told = rests != rested || !rests && state.Reported >= interval;
        if (told) _ships.Write(e, next, reliable: rests != rested);
        else _ships.Keep(e, next);
        bool changed = car.DriveTorque != before.DriveTorque || car.SignedGas != before.SignedGas || car.Powered != before.Powered || car.Steer != before.Steer || MathF.Abs(car.Revs - before.Revs) > 1f || car.Gas != before.Gas || car.Brake != before.Brake || car.Slip != before.Slip || car.Speed != before.Speed;
        if (told || changed && state.Reported >= interval)
        {
            if (rests != rested || rests && changed) DirtyReliable<CarComponent>(e); else Dirty<CarComponent>(e);
            state.Reported = 0f;
        }
    }

    public ShipMotion Step(ShipWorldQuery world, int slot, ShipComponent ship, CarSpaceSystem.Build build,
        Vector3 fall, CarAsks asks, float torque, float dt, bool supportOnly = false)
    {
        var now = ship.Motion;
        var middle = _spaces.Map.Middle(ship.Around) + now.Position;
        var foot = _wormholes.FootOf(ship);
        var contacts = supportOnly ? null : PrepareContacts?.Invoke(slot, ship, build, dt);
        var next = build.Body.Step(now, build.Origin, fall, asks.Steer, torque, asks.Brake, dt, (Vector3 from, Vector3 way, float most, out float far, out Vector3 normal) =>
        {
            bool hits = _wormholes.Raycast(world, slot, foot, middle + from.ToDouble(), way, most, out var hit, out var crossing);
            build.Body.ProbeOwner = (hit.HitSlot, crossing);
            (far, normal) = (hit.Distance, hit.Normal);
            return hits;
        }, asks.Gas, asks.Powered, WaterAt(build.Layout, middle), contacts, supportOnly);
        return next with { Push = Vector3.Lerp(now.Push, next.Push, Math.Clamp(dt / Rules.FeelTime, 0f, 1f)) };
    }

    /// <summary>Asks for the sea under a car that can hover on it.</summary>
    private CarBody.Water? WaterAt(CarLayout car, Vector3D<double> middle)
    {
        if (!_sea.Any || !car.Gear.Any(g => g.Part == CarPart.Pad) || _sea.NearTo(middle, NearSea, waves: true) is not { } near) return null;
        return (Vector3 from, out float over, out Vector3 up) =>
        {
            var there = near.At(middle + from.ToDouble(), waves: true);
            (over, up) = (there.Over, there.Up);
            return true;
        };
    }

    /// <summary>The gauges of a console.</summary>
    private void Tell()
    {
        var rules = Rules;
        Core.World.Query(in Plugs, (ref CarPlugComponent plug, ref MachineIndicatorComponent fitted) =>
        {
            (plug.FuelLevel, plug.RevsLevel, plug.SpeedLevel) = (0f, 0f, 0f);
            if (!Fitted(fitted)) return;
            if (_spaces.EntityOf(_spaces.SlotOf(fitted.Machine)) is var space && (space == Entity.Null || !space.Has<CarComponent>())) return;
            var car = space.Get<CarComponent>();
            if (!_fuel.TryGetValue(car.Grid, out var tanks)) return;
            var (litres, room) = _tanks.FuelIn(tanks);
            plug.FuelLevel = room > 0.0 ? (float)(litres / room) * plug.Full : 0f;
            plug.RevsLevel = car.Revs / rules.MostRevs * plug.Full;
            plug.SpeedLevel = MathF.Abs(car.Speed) / plug.MostSpeed * plug.Full;
        });
    }
}

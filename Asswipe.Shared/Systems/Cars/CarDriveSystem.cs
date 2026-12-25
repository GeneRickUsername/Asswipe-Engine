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
public sealed class CarDriveSystem : EntitySystem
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

    /// <summary>How level the ground has to be for a car to stay where it stands without a brake.</summary>
    private const float Level = 0.9998f;

    /// <summary>Higher over the sea than this (m, and its waves), nothing hovers on it.</summary>
    private const float NearSea = 8f;

    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<int, CarInput> _asked = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -196;

    private CarRulesPrototype Rules => _tanks.Rules;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Cars, (Entity e) => { if (_ships.Decides(e)) _scratch.Add(e); });
        if (_scratch.Count == 0) return;
        Listen();
        foreach (var car in _scratch) Drive(car, deltaTime);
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
        int slot = e.Get<SpaceComponent>().Slot;
        var grid = e.Get<CarComponent>().Grid;
        var (now, input) = (ship.Motion, _asked.GetValueOrDefault(slot));
        if (build.Layout.Engines == 0) input = input with { Start = false };

        var middle = _spaces.Map.Middle(ship.Around) + now.Position;
        Vector3 fall = _gravity.Field.On(ship.Around, middle) * TurningFrame.Gravity;
        float speed = CarBody.SpeedOf(now, build.Layout.Forward);
        bool fuel = build.Layout.Engines > 0 && _tanks.FuelIn(grid).Litres > 0.0;
        state.Engine = state.Engine.Step(Rules, input, fuel, speed / Rules.WheelRadius * 60f / MathF.Tau, build.Body.Pulling > 0, dt, out float torque, out float burnt);
        if (burnt > 0f) _tanks.Burn(grid, burnt);

        // Nobody has to hold the brake of a car that is off.
        float brake = state.Engine.Running ? input.Brake : MathF.Max(input.Brake, input.Start ? 0f : 0.3f);
        var next = now;
        var asks = new CarAsks(input.Steer, input.Reverse ? -input.Gas : input.Gas, brake, state.Engine.Running);
        bool busy = build.Body.Gear.Busy(asks);
        bool waits = !busy && state.Still >= Rules.RestAfter && torque == 0f && (int)(state.Still / Rules.RestAfter) == (int)((state.Still + dt) / Rules.RestAfter);
        if (!waits && Core.WorldQuery is ShipWorldQuery world)
        {
            next = build.Body.Step(now, build.Origin, fall, input.Steer, torque, brake, dt, (Vector3 from, Vector3 way, float most, out float far, out Vector3 normal) =>
            {
                bool hits = _wormholes.Raycast(world, slot, ship, middle + from.ToDouble(), way, most, out var hit);
                (far, normal) = (hit.Distance, hit.Normal);
                return hits;
            }, asks.Gas, asks.Powered, WaterAt(build.Layout, middle));
            next = next with { Push = Vector3.Lerp(now.Push, next.Push, Math.Clamp(dt / Rules.FeelTime, 0f, 1f)) };
        }

        bool level = Vector3D.Dot(Vector3D.Transform(Vector3D<double>.UnitY, next.Rotation), -fall.ToDouble()) >= Level * fall.Length();
        bool still = waits || !busy && build.Body.Touches && torque == 0f && next.Velocity.Length < Rules.RestSpeed && next.Turning.Length() < Rules.RestSpeed && (brake > 0f || level);
        bool rested = state.Still >= Rules.RestAfter;
        state.Still = still ? state.Still + dt : 0f;
        bool rests = state.Still >= Rules.RestAfter;
        if (rests) next = now with { Velocity = default, Turning = default, Fall = fall, Push = Vector3.Transform(-fall, Quaternion.Conjugate(now.Rotation.ToFloat())) };

        ref var car = ref e.Get<CarComponent>();
        var before = car;
        (car.Steer, car.Speed) = (CarBody.SteerAngle(Rules, input.Steer, speed), rests ? 0f : CarBody.SpeedOf(next, build.Layout.Forward));
        (car.Revs, car.Gas) = (state.Engine.Running || state.Engine.Started > 0f ? state.Engine.Revs : 0f, input.Gas);
        (car.Brake, car.Slip) = (brake, waits || rests ? 0f : build.Body.Slides);

        state.Reported += dt;
        bool told = rests != rested || state.Reported >= (rests ? _ships.Rules.Remind : Rules.Report);
        if (told) _ships.Write(e, next, reliable: rests != rested);
        else _ships.Keep(e, next);
        bool changed = car.Steer != before.Steer || MathF.Abs(car.Revs - before.Revs) > 1f || car.Gas != before.Gas || car.Brake != before.Brake || car.Slip != before.Slip || car.Speed != before.Speed;
        if (told || changed && state.Reported >= Rules.Report)
        {
            if (rests != rested || rests && changed) DirtyReliable<CarComponent>(e); else Dirty<CarComponent>(e);
            state.Reported = 0f;
        }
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
            var (litres, room) = _tanks.FuelIn(car.Grid);
            plug.FuelLevel = room > 0.0 ? (float)(litres / room) * plug.Full : 0f;
            plug.RevsLevel = car.Revs / rules.MostRevs * plug.Full;
            plug.SpeedLevel = MathF.Abs(car.Speed) / plug.MostSpeed * plug.Full;
        });
    }
}

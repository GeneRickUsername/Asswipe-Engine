using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Takes cars that are driven off a ship into the space around it, and those that are driven wholly into one aboard, so that they are
/// where others can touch them once they are parked. They keep the speed they really have. Only whoever decides where a car is runs
/// this. Once the ships have moved.
/// </summary>
public sealed class CarBoardingSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarSpaceSystem _cars = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -190; // right after wormholes

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Cars, (Entity e) => { if (_ships.Decides(e)) _scratch.Add(e); });
        bool any = false;
        foreach (var car in _scratch) any |= Cross(car);
        if (any) _ships.Look();
    }

    private bool Cross(Entity car)
    {
        if (_cars.BuildOf(car) is not { } build) return false;
        var ship = car.Get<ShipComponent>();
        int own = car.Get<SpaceComponent>().Slot, around = ship.Around;
        // Where it is, in the space around it.
        var stands = new SpacePose(_spaces.Map.Middle(around) + ship.Motion.Position, ship.Motion.Rotation);
        Vector3 low = build.Layout.Min - build.Origin, high = build.Layout.Max - build.Origin;

        bool In(int slot, SpacePose at, double margin) =>
            _ships.HullOf(slot) is { } hull && hull.HoldsBox(at.Then(new SpacePose(-_spaces.Map.Middle(slot), Quaternion<double>.Identity)), low, high, margin);

        int to = around;
        if (_ships.HullOf(around) != null && !In(around, stands, ShipHull.Sole)) to = _ships.Around(around);
        else
        {
            float smallest = float.PositiveInfinity;
            foreach (int slot in _ships.Slots)
            {
                if (slot == own || _ships.Around(slot) != around || _spaces.EntityOf(slot) is var space && (space == Entity.Null || space.Has<CarComponent>())) continue;
                if (_ships.HullOf(slot)!.Value.Volume is var volume && volume < smallest && _ships.Between(around, slot, out var into) && In(slot, stands.Then(into), 0.0)) (to, smallest) = (slot, volume);
            }
        }
        if (to == around || !_ships.Between(around, to, out var pose)) return false;

        var (now, next) = (ship.Motion, stands.Then(pose));
        var velocity = Vector3D.Transform(now.Velocity, pose.Turn);
        Vector3 turning = now.Turning;
        if (_ships.Around(around) == to)
        {
            velocity += _ships.VelocityAt(around, stands.Offset).ToDouble();
            turning += Turning(around, stands.Turn);
        }
        else
        {
            velocity -= Vector3D.Transform(_ships.VelocityAt(to, next.Offset).ToDouble(), pose.Turn);
            turning -= Turning(to, next.Turn);
        }
        _ships.Carry(car, to, now with
        {
            Position = next.Offset - _spaces.Map.Middle(to), Rotation = Quaternion<double>.Normalize(next.Turn),
            Velocity = velocity, Turning = turning, Fall = Vector3.Transform(now.Fall, pose.TurnFloat)
        });
        return true;
    }

    /// <summary>How a ship turns, about the axes of a car that is turned like this aboard.</summary>
    private Vector3 Turning(int ship, Quaternion<double> car) =>
        Vector3.Transform(_ships.MotionOf(ship)?.Turning ?? Vector3.Zero, new SpacePose(default, car).Back.TurnFloat);
}

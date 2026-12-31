using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Takes cars through wormholes with all that is aboard: those stay where they are in the car's own space, and that goes on in the throat
/// or on the other side (<see cref="WormholeRide"/>). Only whoever decides where a car is runs this. Once the ships have moved.
/// </summary>
public sealed class WormholeCarSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    /// <summary>How far before a mouth (m) a car ends up when its throat closes.</summary>
    private const double Clearance = 0.5;

    private readonly List<(Entity Car, SpacePose Way)> _crossing = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -191;

    public override void Update(float deltaTime)
    {
        if (_wormholes.Open.Count == 0) return;
        Find(NextFrom);
        Cross();
    }

    /// <summary>Puts the cars in a throat outside, each at the end that is nearer.</summary>
    public void Clear(Wormhole hole)
    {
        Find(foot => !WormholeThroat.Holds(hole, foot) ? null
            : WormholeRide.Out(WormholeThroat.At(hole, foot).Depth * 2.0 > hole.Length ? hole.Back : hole, foot, Clearance));
        Cross();
    }

    /// <summary>What is solid along a line from a point of a car, on whichever side of a mouth that point is.</summary>
    /// <param name="own">The car's own space.</param>
    /// <param name="origin">In the space the car drives in.</param>
    public bool Raycast(ShipWorldQuery world, int own, in ShipComponent car, in Vector3D<double> origin, Vector3 direction, float most, out WorldHit hit) =>
        Raycast(world, own, FootOf(car), origin, direction, most, out hit, out _);

    public bool Raycast(ShipWorldQuery world, int own, in Vector3D<double> foot, in Vector3D<double> origin, Vector3 direction, float most, out WorldHit hit, out SpacePose? crossing)
    {
        crossing = null;
        if (_wormholes.Open.Count > 0)
        {
            var open = _wormholes.Open;
            for (int i = 0; i < open.Count; i++)
            {
                var hole = open[i];
                // A projected point inside the mouth is within one radius horizontally
                // and one vertically of its floor centre. Throats use separate coordinates.
                double reach = 2 * hole.Radius + Math.Abs(hole.Raise);
                if ((origin - hole.Near.Center).LengthSquared > reach * reach && !WormholeThroat.Holds(hole, foot)) continue;
                if (WormholeRide.Ahead(hole, foot, origin) is { } way)
                {
                    crossing = way;
                    bool hits = world.RaycastFor(own, way.Of(origin), Vector3.Transform(direction, way.TurnFloat), most, out hit);
                    hit.Normal = Vector3.Transform(hit.Normal, way.Back.TurnFloat);
                    return hits;
                }
            }
        }
        return world.RaycastFor(own, origin, direction, most, out hit);
    }

    private SpacePose? NextFrom(Vector3D<double> foot)
    {
        foreach (var hole in _wormholes.Open) if (WormholeRide.Next(hole, foot) is { } way) return way;
        return null;
    }

    private void Find(Func<Vector3D<double>, SpacePose?> next)
    {
        _crossing.Clear();
        Core.World.Query(in Cars, (Entity e, ref ShipComponent ship) =>
        {
            if (_ships.Decides(e) && next(FootOf(ship)) is { } way) _crossing.Add((e, way));
        });
    }

    private void Cross()
    {
        bool any = false;
        foreach (var (car, way) in _crossing)
        {
            var ship = car.Get<ShipComponent>();
            int own = car.Get<SpaceComponent>().Slot, to = _spaces.SlotAt(way.Of(FootOf(ship)));
            // Not into something that it carries itself.
            if (to == own || _ships.Inside(to, own)) continue;
            var now = ship.Motion;
            _ships.Carry(car, to, now with
            {
                Position = way.Of(_spaces.Map.Middle(ship.Around) + now.Position) - _spaces.Map.Middle(to),
                Rotation = Quaternion<double>.Normalize(way.Turn * now.Rotation),
                Velocity = Vector3D.Transform(now.Velocity, way.Turn),
                Fall = Vector3.Transform(now.Fall, way.TurnFloat)
            });
            any = true;
        }
        if (any) _ships.Look();
    }

    /// <summary>The middle of its underside, in the space around it.</summary>
    internal Vector3D<double> FootOf(in ShipComponent ship) =>
        new SpacePose(_spaces.Map.Middle(ship.Around) + ship.Motion.Position, ship.Motion.Rotation).Of((ship.HullCenter - Vector3.UnitY * ship.HullSize.Y * 0.5f).ToDouble());
}

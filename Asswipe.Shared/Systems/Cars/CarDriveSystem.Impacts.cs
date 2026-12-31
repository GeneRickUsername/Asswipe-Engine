using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

public sealed partial class CarDriveSystem
{
    private readonly List<(Entity Source, Vector3D<double> Origin, CarBody.Reaction Hit)> _impacts = [];
    private readonly HashSet<Entity> _woken = [], _changedByImpact = [];

    // Run after all drives. A target that appeared earlier in the query must get
    // the same impulse as one that would otherwise have its velocity zeroed by sleep.
    private void ResolveImpacts()
    {
        _woken.Clear();
        _changedByImpact.Clear();
        foreach (var (source, origin, hit) in _impacts)
        {
            var target = _spaces.EntityOf(hit.Slot);
            if (target == Entity.Null || source == target || !target.Has<CarStateComponent>() ||
                !target.Has<CarComponent>() || !target.Has<ShipComponent>() || !_ships.Decides(target)) continue;
            // A pad may still be correcting its height when the first hit arrives.
            // Avoid dispatching a second response for two moving chassis.
            var other = target.Get<ShipComponent>();
            if (!target.Get<CarComponent>().Sleeping && !_woken.Contains(target) &&
                (other.Velocity.LengthSquared > 0.04 || other.Turning.LengthSquared() > 0.04f ||
                 hit.Impulse.LengthSquared() < 4f)) continue;
            if (_cars.BuildOf(source) is not { } a || _cars.BuildOf(target) is not { } b) continue;
            var before = source.Get<ShipComponent>();
            var crossing = hit.Crossing ?? SpacePose.Same;
            var point = origin + hit.Point.ToDouble();
            var there = crossing.Of(point);
            if (_spaces.SlotAt(there) != other.Around) continue;
            var armA = Arm(a, before, point);
            var armB = Arm(b, other, there);
            float magnitude = hit.Impulse.Length();
            if (!(magnitude > 0.001f)) continue;
            Vector3 axis = hit.Impulse / magnitude;
            float massA = CarBody.Heavy(a.Layout, before.Motion.Rotation.ToFloat(), armA, axis);
            float massB = CarBody.Heavy(b.Layout, other.Motion.Rotation.ToFloat(), armB, Vector3.Transform(axis, crossing.TurnFloat));
            // The isolated solver already stopped A against an infinite mass.
            // Return the excess to A, transferring the remainder to B.
            float share = massB / (massA + massB);
            if (!(share is > 0 and < 1)) continue;
            Apply(source, a, before, armA, hit.Impulse * (1 - share));
            Apply(target, b, other, armB, Vector3.Transform(hit.Impulse * share, crossing.TurnFloat));
            _woken.Add(target);
        }
        foreach (var entity in _changedByImpact)
        {
            _ships.Write(entity, entity.Get<ShipComponent>().Motion, reliable: true);
            DirtyReliable<CarComponent>(entity);
        }
    }

    private Vector3 Arm(CarSpaceSystem.Build build, ShipComponent ship, Vector3D<double> point) =>
        (point - _spaces.Map.Middle(ship.Around) - ship.Position).ToFloat()
        - Vector3.Transform(build.Layout.Center - build.Origin, ship.Motion.Rotation.ToFloat());

    /// <summary>A dynamic object struck a proxy of the sleeping chassis in the surrounding space.</summary>
    public void Wake(int slot)
    {
        var entity = _spaces.EntityOf(slot);
        if (entity == Entity.Null || !entity.Has<CarStateComponent>() || !entity.Has<CarComponent>() ||
            !entity.Get<CarComponent>().Sleeping || !_ships.Decides(entity)) return;
        entity.Get<CarStateComponent>().Still = 0;
        entity.Get<CarComponent>().Sleeping = false;
        DirtyReliable<CarComponent>(entity);
        _ships.Write(entity, entity.Get<ShipComponent>().Motion, reliable: true);
    }

    private void Apply(Entity entity, CarSpaceSystem.Build build, ShipComponent ship, Vector3 arm, Vector3 impulse)
    {
        var motion = ship.Motion;
        var q = motion.Rotation.ToFloat();
        var center = Vector3.Transform(build.Layout.Center - build.Origin, q);
        var spin = Vector3.Transform(motion.Turning, q);
        var speed = motion.Velocity.ToFloat() + Vector3.Cross(spin, center);
        CarBody.Push(build.Layout, ref speed, ref spin, q, arm, impulse);
        if (spin.Length() is var rate && rate > Rules.MostTurning) spin *= Rules.MostTurning / rate;
        var velocity = (speed - Vector3.Cross(spin, center)).ToDouble();
        ref var state = ref entity.Get<CarStateComponent>();
        state.Still = 0;
        ref var car = ref entity.Get<CarComponent>();
        car.Sleeping = false;
        if (car.Solver != 0)
        {
            // A pre-impact prediction must not overwrite the response.
            car.Solver = 0;
            car.Lease++;
            state.Sequence = 0;
            state.RetryAt = Core.NetworkMessageManager.Clock.Now.TotalSeconds + 0.25;
        }
        _ships.Keep(entity, motion with { Velocity = velocity, Turning = Vector3.Transform(spin, Quaternion.Conjugate(q)) });
        _changedByImpact.Add(entity);
    }
}

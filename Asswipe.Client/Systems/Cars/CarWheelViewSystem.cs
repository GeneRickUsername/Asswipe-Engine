using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Draws the wheels of cars: they turn as fast as it drives, the front ones steer, and all of them hang down to the ground as far as
/// their springs let them. A parked car keeps its wheels as they were.
/// </summary>
public sealed class CarWheelViewSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription Crafts = new QueryDescription().WithAll<TransformComponent>().WithAny<HullCageComponent, FrameGraphComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    /// <summary>A wheel looks for the ground from this far (m) over the middle of its block, and drops at most this fast (m/s).</summary>
    private const float Over = 0.4f, Drops = 3f;

    private sealed class Wheel
    {
        public Entity Drawn = Entity.Null;
        public float Drop, Rolled;
        /// <summary>What it stands on, in the space around the car. Null in the air.</summary>
        public WorldHit? On;
    }

    /// <summary>How a wheel of a car that is driven stands now.</summary>
    /// <param name="At">Its middle, in the space of the car.</param>
    /// <param name="Drop">How far (m) it hangs under the middle of its block.</param>
    /// <param name="On">What it stands on, if anything. The distance is from <paramref name="Eye"/>, straight down the car.</param>
    /// <param name="Eye">In the space around the car.</param>
    public readonly record struct Stand(SpillCell Cell, bool Sprung, Vector3D<double> At, float Drop, WorldHit? On, Vector3D<double> Eye, Vector3 Down);

    private sealed class View
    {
        public int Revision = -1;
        public CardinalSide Forward;
        public CarLayout? Layout;
        public readonly Dictionary<SpillCell, Wheel> Wheels = new();
    }

    private readonly Dictionary<Entity, View> _views = new();
    private readonly Dictionary<Entity, Entity> _driven = new();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139; // after the cars have moved and their blocks are drawn

    public override void Update(float deltaTime)
    {
        _driven.Clear();
        Core.World.Query(in Cars, (Entity e, ref CarComponent car) => _driven[car.Grid] = e);
        _scratch.Clear();
        Core.World.Query(in Crafts, (Entity e) => _scratch.Add(e));
        foreach (var gone in _views.Keys.Where(e => !_scratch.Contains(e)).ToList())
        {
            foreach (var wheel in _views[gone].Wheels.Values) Drop(wheel);
            _views.Remove(gone);
        }
        foreach (var craft in _scratch) Show(craft, deltaTime);
    }

    /// <summary>How the wheels of a craft that is driven stand since the last update.</summary>
    public IEnumerable<Stand> StandsOf(Entity grid)
    {
        if (!_views.TryGetValue(grid, out var view) || view.Layout == null || !_driven.TryGetValue(grid, out var space) || !SkeletonHierarchy.IsAlive(space)) yield break;
        var stands = grid.Get<TransformComponent>();
        foreach (var at in view.Layout.Wheels)
        {
            var wheel = view.Wheels[at.Cell];
            var (eye, down) = EyeOf(space, stands, at.At);
            yield return new Stand(at.Cell, at.Sprung, ToWorld(stands, at.At - Vector3.UnitY * wheel.Drop), wheel.Drop, wheel.On, eye, down);
        }
    }

    private void Show(Entity e, float dt)
    {
        if (!_views.TryGetValue(e, out var view)) _views[e] = view = new View();
        bool drives = _driven.TryGetValue(e, out var space);
        var car = drives ? space.Get<CarComponent>() : new CarComponent { Forward = view.Forward };
        int revision = e.Has<HullCageComponent>() ? (e.Get<HullCageComponent>().Cage?.Revision ?? 0)
            : e.Has<FrameGraphComponent>() ? (e.Get<FrameGraphComponent>().Graph?.Revision ?? 0) : 0;
        if (revision != view.Revision || car.Forward != view.Forward) Look(view, e, revision, car.Forward);
        if (view.Layout == null) return;

        var rules = _tanks.Rules;
        var stands = e.Get<TransformComponent>();
        Vector3 ahead = car.Forward.Normal();
        foreach (var at in view.Layout.Wheels)
        {
            var wheel = view.Wheels[at.Cell];
            if (drives)
            {
                float most = at.Sprung ? rules.SprungDrop : rules.RigidDrop, wants = Ground(space, stands, at.At, most, rules, out wheel.On);
                wheel.Drop = wants < wheel.Drop ? wants : MathF.Min(wants, wheel.Drop + Drops * dt);
                wheel.Rolled = (wheel.Rolled + car.Speed / rules.WheelRadius * dt) % MathF.Tau;
            }
            var turn = Quaternion.CreateFromAxisAngle(Vector3.Cross(Vector3.UnitY, ahead), wheel.Rolled);
            // Its model turns about X, and has its outside there.
            var set = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-at.Axis.Z, at.Axis.X));
            var steer = at.Steers ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, -car.Steer * MathF.PI / 180f) : Quaternion.Identity;
            if (!SkeletonHierarchy.IsAlive(wheel.Drawn)) wheel.Drawn = Proto.SpawnFromPrototype(rules.WheelView);
            if (!SkeletonHierarchy.IsAlive(wheel.Drawn)) continue;
            ref var t = ref wheel.Drawn.Get<TransformComponent>();
            t.Position = ToWorld(stands, at.At - Vector3.UnitY * wheel.Drop);
            t.Rotation = Quaternion.Normalize(stands.Rotation * steer * turn * set);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    private void Look(View view, Entity root, int revision, CardinalSide forward)
    {
        (view.Revision, view.Forward) = (revision, forward);
        var layout = CarLayout.OfCraft(Core.World, root, forward);
        view.Layout = layout.Wheels.Count > 0 ? layout : null;
        var cells = view.Layout?.Wheels.Select(w => w.Cell).ToHashSet() ?? [];
        foreach (var gone in view.Wheels.Keys.Where(c => !cells.Contains(c)).ToList())
        {
            Drop(view.Wheels[gone]);
            view.Wheels.Remove(gone);
        }
        foreach (var cell in cells) view.Wheels.TryAdd(cell, new Wheel());
    }

    private void Drop(Wheel wheel)
    {
        if (SkeletonHierarchy.IsAlive(wheel.Drawn)) DespawnEntity(wheel.Drawn);
    }

    /// <summary>How far a wheel hangs under the middle of its block (m).</summary>
    private float Ground(Entity space, in TransformComponent stands, Vector3 at, float most, CarRulesPrototype rules, out WorldHit? on)
    {
        on = null;
        if (Core.WorldQuery is not ShipWorldQuery world) return most;
        var (eye, down) = EyeOf(space, stands, at);
        if (!world.RaycastFor(space.Get<SpaceComponent>().Slot, eye, down, Over + most + rules.WheelRadius, out var hit)) return most;
        on = hit;
        return Math.Clamp(hit.Distance - Over - rules.WheelRadius, -Over, most);
    }

    private static Vector3D<double> ToWorld(in TransformComponent t, Vector3 local) =>
        t.Position + Vector3.Transform(local, t.Rotation).ToDouble();

    /// <summary>Where a wheel looks for the ground from, and which way, in the space around the car.</summary>
    private (Vector3D<double> Eye, Vector3 Down) EyeOf(Entity space, in TransformComponent stands, Vector3 at)
    {
        var ship = space.Get<ShipComponent>();
        var turn = ship.Motion.Rotation.ToFloat();
        Vector3 up = Vector3.Transform(Vector3.UnitY, turn);
        Vector3 from = Vector3.Transform((ToWorld(stands, at) - _spaces.Map.Middle(space.Get<SpaceComponent>().Slot)).ToFloat(), turn) + up * Over;
        return (_spaces.Map.Middle(ship.Around) + ship.Motion.Position + from.ToDouble(), -up);
    }
}

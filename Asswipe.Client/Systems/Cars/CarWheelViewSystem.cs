using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Blocks;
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

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();

    /// <summary>A wheel looks for the ground from this far (m) over the middle of its block, and drops at most this fast (m/s).</summary>
    private const float Over = 0.4f, Drops = 3f;

    private sealed class Wheel
    {
        public Entity Drawn = Entity.Null;
        public float Drop, Rolled;
    }

    private sealed class View
    {
        public int Revision = -1;
        public BlockSide Forward;
        public CarLayout? Layout;
        public readonly Dictionary<BlockCell, Wheel> Wheels = new();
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
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        foreach (var gone in _views.Keys.Where(e => !_scratch.Contains(e)).ToList())
        {
            foreach (var wheel in _views[gone].Wheels.Values) Drop(wheel);
            _views.Remove(gone);
        }
        foreach (var grid in _scratch) Show(grid, deltaTime);
    }

    private void Show(Entity e, float dt)
    {
        if (e.Get<BlockGridComponent>().Grid is not { } grid) return;
        if (!_views.TryGetValue(e, out var view)) _views[e] = view = new View();
        bool drives = _driven.TryGetValue(e, out var space);
        var car = drives ? space.Get<CarComponent>() : new CarComponent { Forward = view.Forward };
        int revision = grid.Chunks.Aggregate(17, (all, chunk) => HashCode.Combine(all, chunk.X, chunk.Y, chunk.Z, chunk.Revision));
        if (revision != view.Revision || car.Forward != view.Forward) Look(view, grid, revision, car.Forward);
        if (view.Layout == null) return;

        var rules = _tanks.Rules;
        var stands = e.Get<TransformComponent>();
        Vector3 ahead = car.Forward.Normal();
        foreach (var at in view.Layout.Wheels)
        {
            var wheel = view.Wheels[at.Cell];
            if (drives)
            {
                float most = at.Sprung ? rules.SprungDrop : rules.RigidDrop, wants = Ground(space, stands, at.At, most, rules);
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
            t.Position = BlockGridSystem.ToWorld(stands, at.At - Vector3.UnitY * wheel.Drop);
            t.Rotation = Quaternion.Normalize(stands.Rotation * steer * turn * set);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    private void Look(View view, BlockGrid grid, int revision, BlockSide forward)
    {
        (view.Revision, view.Forward) = (revision, forward);
        view.Layout = CarLayout.HasWheels(grid, Core.Blocks) ? CarLayout.Of(grid, Core.Blocks, forward) : null;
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
    private float Ground(Entity space, in TransformComponent stands, Vector3 at, float most, CarRulesPrototype rules)
    {
        var ship = space.Get<ShipComponent>();
        int slot = space.Get<SpaceComponent>().Slot;
        if (Core.WorldQuery is not ShipWorldQuery world) return most;
        var turn = ship.Motion.Rotation.ToFloat();
        Vector3 up = Vector3.Transform(Vector3.UnitY, turn);
        Vector3 from = Vector3.Transform((BlockGridSystem.ToWorld(stands, at) - _spaces.Map.Middle(slot)).ToFloat(), turn) + up * Over;
        var eye = _spaces.Map.Middle(ship.Around) + ship.Motion.Position + from.ToDouble();
        return world.RaycastFor(slot, eye, -up, Over + most + rules.WheelRadius, out var hit) ? Math.Clamp(hit.Distance - Over - rules.WheelRadius, -Over, most) : most;
    }
}

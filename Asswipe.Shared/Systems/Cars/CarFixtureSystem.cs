using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// The chairs and machines on a car are part of what it hits things with. What that does to their bolts bends them, and then tears
/// them off (<see cref="TumbleSystem"/>). Only whoever decides runs this. Runs between <see cref="CarSpaceSystem"/> and <see cref="CarDriveSystem"/>.
/// </summary>
public sealed class CarFixtureSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private ChairSystem _chairs = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent, SpaceComponent>();
    private static readonly QueryDescription Things = new QueryDescription().WithAll<TransformComponent>().WithAny<ChairComponent, MachineComponent>().WithNone<ParentComponent, TumblingComponent>();

    /// <summary>Half as wide as a head (m).</summary>
    private const float Head = 0.12f;

    private readonly List<Entity> _driven = [];
    private readonly Dictionary<int, List<Entity>> _bySlot = new();
    private readonly Dictionary<Entity, CarFixture> _fixtures = new(), _before = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -197;

    private CarRulesPrototype Rules => _tanks.Rules;

    /// <summary>Nothing holds it: it was torn off, or someone unbolted it.</summary>
    public static bool Loose(Entity e) => e.Has<BoltedComponent>() && e.Get<BoltedComponent>().Loose;

    public override void Update(float deltaTime)
    {
        _driven.Clear();
        Core.World.Query(in Cars, (Entity e) => { if (_ships.Decides(e)) _driven.Add(e); });
        _before.Clear();
        foreach (var (thing, fixture) in _fixtures) _before[thing] = fixture;
        _fixtures.Clear();
        foreach (var list in _bySlot.Values) list.Clear();
        if (_driven.Count > 0 || !Core.IsServer && _ships.Slots.Any())
            Core.World.Query(in Things, (Entity e) =>
            {
                int slot = _spaces.SlotOf(e);
                if (!_bySlot.TryGetValue(slot, out var list)) _bySlot[slot] = list = [];
                list.Add(e);
            });
        foreach (var car in _driven)
        {
            if (_cars.BuildOf(car) is not { } build) continue;
            int slot = car.Get<SpaceComponent>().Slot;
            var stands = car.Get<CarComponent>().Grid.Get<TransformComponent>();
            if (!_bySlot.TryGetValue(slot, out var things)) { build.Body.Fixtures = []; continue; }
            var fixtures = new List<CarFixture>();
            foreach (var thing in things)
            {
                if (Loose(thing))
                {
                    if (Slips(car, thing, deltaTime)) FallOff(car, thing);
                    continue;
                }
                if (!thing.Has<BoltedComponent>()) AddComponent(thing, new BoltedComponent());
                if (!thing.Has<BoltStrainComponent>()) AddComponent(thing, new BoltStrainComponent());
                Strain(car, thing, stands, _before.TryGetValue(thing, out var was) ? was.Pushed : Vector3.Zero, deltaTime);
                if (Loose(thing)) continue;
                var fixture = Fixture(thing, stands);
                _fixtures[thing] = fixture;
                fixtures.Add(fixture);
            }
            build.Body.Fixtures = fixtures;
        }
    }

    private CarFixture Fixture(Entity thing, TransformComponent stands)
    {
        var t = thing.Get<TransformComponent>();
        var (center, size) = BoxOf(thing);
        Vector3 Local(Vector3 p) => Vector3.Transform((t.Position + Vector3.Transform(p, t.Rotation).ToDouble() - stands.Position).ToFloat(), Quaternion.Inverse(stands.Rotation));
        return new CarFixture
        {
            Center = Local(center), Size = size, Turn = Quaternion.Inverse(stands.Rotation) * t.Rotation,
            Points = [.. PointsOf(thing, under: false).Select(Local)]
        };
    }

    /// <summary>Only contact geometry is needed on a delegated client. Bolt damage stays on the server.</summary>
    public void Predict(int slot, Entity grid, CarSpaceSystem.Build build)
    {
        var stands = grid.Get<TransformComponent>();
        var fixtures = new List<CarFixture>();
        if (_bySlot.TryGetValue(slot, out var things))
            foreach (var e in things)
                if (!Loose(e)) fixtures.Add(Fixture(e, stands));
        build.Body.Fixtures = fixtures;
    }

    /// <summary>A chair or a machine that is no device to carry around.</summary>
    public static bool Stands(Entity e) => SkeletonHierarchy.IsAlive(e) && (e.Has<ChairComponent>() || e.Has<MachineComponent>()) && e.Has<TransformComponent>() &&
        !e.Has<ParentComponent>() && !e.Has<ItemComponent>() && BoxOf(e).Size is { X: > 0f, Y: > 0f, Z: > 0f };

    /// <summary>The box round something, in its own coordinates.</summary>
    public static (Vector3 Center, Vector3 Size) BoxOf(Entity thing) => thing.Has<ChairComponent>()
        ? (thing.Get<ChairComponent>().Center, thing.Get<ChairComponent>().Size)
        : (thing.Get<MachineComponent>().SolidCenter, thing.Get<MachineComponent>().SolidSize);

    /// <summary>What of a chair or machine can hit something, in its own coordinates. Whoever sits there sticks out over it.</summary>
    public List<Vector3> PointsOf(Entity thing, bool under)
    {
        var (center, size) = BoxOf(thing);
        if (size is not { X: > 0f, Y: > 0f, Z: > 0f }) return [];
        var points = CarFixture.Round(center, size, under);
        if (thing.Has<ChairComponent>() && _chairs.Sitter(thing) != Entity.Null)
            points.AddRange(CarFixture.Round(thing.Get<ChairComponent>().Seat + Vector3.UnitY * (Rules.SitterHeight - Head), new Vector3(Head * 2f), under: false));
        return points;
    }

    private void Strain(Entity car, Entity thing, in TransformComponent stands, Vector3 pushed, float dt)
    {
        if (dt <= 0f) return;
        ref var strain = ref thing.Get<BoltStrainComponent>();
        ref var bolts = ref thing.Get<BoltedComponent>();
        strain.Now = strain.Now.Step(pushed.Length(), dt, Rules.BoltGives, bolts.Holds, bolts.Breaks, out float harm);
        if (harm > 0f && Harm(thing, Vector3.Transform(pushed, stands.Rotation), harm)) FallOff(car, thing);
    }

    /// <summary>Takes some of its integrity.</summary>
    /// <param name="pushed">The way it was pushed, in the space it is in.</param>
    /// <returns>Whether that was the last of it.</returns>
    public bool Harm(Entity thing, Vector3 pushed, float harm)
    {
        if (thing.Get<BoltedComponent>().Integrity >= 1f || !thing.Has<MountedComponent>()) Remember(thing);
        ref var bolts = ref thing.Get<BoltedComponent>();
        harm = MathF.Min(harm, bolts.Integrity);
        bolts.Integrity -= harm;
        if (bolts.Integrity < 0.001f) bolts.Integrity = 0f;
        bool broken = bolts.Broken;
        DirtyReliable<BoltedComponent>(thing);
        float left = bolts.Integrity;
        if (!broken) Lean(thing, pushed, harm);
        var ev = new BoltsHarmedEvent(harm, left);
        EventBus.Raise(thing, ref ev);
        return broken;
    }

    /// <summary>Keeps where it stood before it was harmed, for whoever mends it.</summary>
    private void Remember(Entity thing)
    {
        int slot = _spaces.SlotOf(thing);
        var t = thing.Get<TransformComponent>();
        var space = _spaces.EntityOf(slot);
        var stood = new MountedComponent { Slot = slot, Position = t.Position, Rotation = t.Rotation };
        if (space != Entity.Null && space.Has<CarComponent>())
        {
            var grid = space.Get<CarComponent>().Grid;
            var on = grid.Get<TransformComponent>();
            stood = new MountedComponent { Grid = grid, On = Vector3.Transform((t.Position - on.Position).ToFloat(), Quaternion.Inverse(on.Rotation)), Rotation = Quaternion.Normalize(Quaternion.Conjugate(on.Rotation) * t.Rotation) };
        }
        if (thing.Has<MountedComponent>()) thing.Set(stood); else AddComponent(thing, stood);
    }

    /// <summary>Bent bolts let it lean the way it was pushed.</summary>
    private void Lean(Entity thing, Vector3 pushed, float harm)
    {
        ref var t = ref thing.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation), about = Vector3.Cross(up, pushed);
        about = about.Length() > 1e-3f * pushed.Length() ? Vector3.Normalize(about) : Vector3.Transform(Vector3.UnitX, t.Rotation);
        t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(about, harm * Rules.BoltLeans * MathF.PI / 180f) * t.Rotation);
        t.WorldMatrix = t.LocalMatrix;
        DirtyReliable<TransformComponent>(thing);
    }

    /// <summary>It goes on as fast as the car did there, but on its own.</summary>
    private void FallOff(Entity car, Entity thing)
    {
        int slot = car.Get<SpaceComponent>().Slot;
        if (!_ships.Between(slot, _ships.Around(slot), out var pose) || _ships.MotionOf(slot) is not { } motion) return;
        var at = thing.Get<TransformComponent>();
        var moves = motion.VelocityAt(at.Position - _spaces.Map.Middle(slot)).ToFloat();
        var turning = Vector3.Transform(motion.Turning, Quaternion.Conjugate(at.Rotation));
        // Whoever sits in it goes along.
        _spaces.Cross(thing, pose.Of(at.Position), pose.TurnFloat);
        DirtyReliable<TransformComponent>(thing);
        AddComponent(thing, new TumblingComponent { From = slot, Velocity = moves, Turning = turning });
    }

    /// <summary>What only stands on a car stays there by friction: whether the car has just moved out from under it.</summary>
    private bool Slips(Entity car, Entity thing, float dt)
    {
        if (thing.Has<DraggedComponent>() || _ships.MotionOf(car.Get<SpaceComponent>().Slot) is not { } motion) return false;
        if (!thing.Has<BoltStrainComponent>()) AddComponent(thing, new BoltStrainComponent());
        ref var strain = ref thing.Get<BoltStrainComponent>();
        // In a car's space nothing is turned: its up is +Y.
        Vector3 slips = strain.Slipped - new Vector3(motion.Push.X, 0f, motion.Push.Z) * dt;
        float fast = slips.Length(), holds = Rules.Scrape * MathF.Max(0f, motion.Push.Y) * dt;
        strain.Slipped = fast > holds ? slips * (1f - holds / fast) : Vector3.Zero;
        if (strain.Slipped.Length() < Rules.LooseSlips) return false;
        strain.Slipped = Vector3.Zero;
        return true;
    }
}

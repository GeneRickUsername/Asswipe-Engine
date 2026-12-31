using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Promotes a continuous craft root (<see cref="HullCageComponent"/> or <see cref="FrameGraphComponent"/> with wheels or tracks)
/// into a drivable <see cref="CarComponent"/> ship space when crew sit or operate a console aboard, and parks it when idle &amp; empty.
/// </summary>
public sealed class CarSpaceSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription CraftRoots = new QueryDescription().WithAll<TransformComponent>().WithAny<HullCageComponent, FrameGraphComponent>();
    private static readonly QueryDescription Sitting = new QueryDescription().WithAll<SeatedComponent, TransformComponent>();
    private static readonly QueryDescription Driving = new QueryDescription().WithAll<MachineOperatorComponent, TransformComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent, SpaceComponent>();
    private static readonly QueryDescription Plugs = new QueryDescription().WithAll<CarPlugComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Loose = new QueryDescription().WithAll<TransformComponent>().WithNone<ParentComponent>()
        .WithAny<ItemComponent, WeaponItemComponent, FloorItemComponent, ArmorPieceComponent, ItemPlacementComponent, ChairComponent, MachineComponent, CombatMovementComponent, TrackAssemblyComponent, WheelAssemblyComponent, WingAssemblyComponent, TurretRingComponent>();

    private const float Every = 0.2f;

    public sealed record Build(CarLayout Layout, Vector3 Origin, CarBody Body, CarStrike Strike);

    private readonly Dictionary<Entity, Build> _builds = new();
    private readonly List<Entity> _scratch = [];
    private float _waited;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -198;

    private CarRulesPrototype Rules => _tanks.Rules;

    public Build? BuildOf(Entity car)
    {
        var craft = car.Get<CarComponent>().Grid;
        if (!SkeletonHierarchy.IsAlive(craft)) return null;
        if (_builds.TryGetValue(car, out var known)) return known;
        var layout = CarLayout.OfCraft(Core.World, craft, car.Get<CarComponent>().Forward);
        var origin = layout.Center;
        var body = new CarBody(layout, Rules);
        return _builds[car] = new Build(layout, origin, body, new CarStrike(layout, Rules));
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Cars, (Entity e) => _scratch.Add(e));
        foreach (var gone in _builds.Keys.Where(e => !e.IsAlive()).ToList()) _builds.Remove(gone);
        foreach (var car in _scratch) if (_ships.Decides(car) && Done(car)) Park(car);

        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        var chairs = new List<Entity>();
        Core.World.Query(in Sitting, (ref SeatedComponent seated) => { if (Asswipe.Shared.Furniture.Chairs.IsChair(seated.Chair)) chairs.Add(seated.Chair); });
        foreach (var chair in chairs)
            if (Under(chair) is var craft && craft != Entity.Null) Start(craft, chair);

        var standing = new List<(Entity Person, Entity Console)>();
        Core.World.Query(in Driving, (Entity e, ref MachineOperatorComponent op) => { if (!e.Has<SeatedComponent>() && Plugged(op.Machine)) standing.Add((e, op.Machine)); });
        foreach (var (person, console) in standing)
            if (Under(person) is var craft && craft != Entity.Null && craft == Under(console)) Start(craft, console);
    }

    private bool Plugged(Entity machine)
    {
        bool plugged = false;
        if (SkeletonHierarchy.IsAlive(machine) && !CarFixtureSystem.Loose(machine))
            Core.World.Query(in Plugs, (ref MachineIndicatorComponent fitted) => plugged |= fitted.Machine == machine);
        return plugged;
    }

    private bool Done(Entity car)
    {
        if (BuildOf(car) == null) return true;
        if (car.Get<CarStateComponent>() is var state && (state.Still < Rules.ParkAfter || state.Engine.Running)) return false;
        if (_spaces.EntityOf(car.Get<ShipComponent>().Around) is var around && around != Entity.Null && around.Has<WormholeThroatComponent>()) return false;
        int slot = car.Get<SpaceComponent>().Slot;
        bool someone = false;
        Core.World.Query(in Sitting, (Entity e) => someone |= _spaces.SlotOf(e) == slot);
        Core.World.Query(in Driving, (Entity e, ref MachineOperatorComponent op) => someone |= _spaces.SlotOf(e) == slot && Plugged(op.Machine));
        return !someone;
    }

    private Entity Under(Entity chair)
    {
        var at = chair.Get<TransformComponent>().Position;
        int slot = _spaces.SlotAt(at);
        var found = Entity.Null;
        if (_spaces.EntityOf(slot) is var space && space != Entity.Null && space.Has<CarComponent>()) return found;
        Core.World.Query(in CraftRoots, (Entity e, ref TransformComponent t) =>
        {
            if (found != Entity.Null || !_ships.Decides(e) || _spaces.SlotAt(t.Position) != slot || (t.Position - at).Length > 12.0) return;
            var layout = CarLayout.OfCraft(Core.World, e, CardinalSide.North);
            if (layout.Wheels.Count < 2 && layout.Gear.Count == 0) return;
            var local = Vector3.Transform((at - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
            if (layout.Carries(local, 1.0f)) found = e;
        });
        return found;
    }

    private CardinalSide Ahead(in TransformComponent stands, Entity chair, Func<Entity, bool> aboard)
    {
        var back = Quaternion.Conjugate(stands.Rotation);
        Vector3? ahead = null;
        Core.World.Query(in Plugs, (ref MachineIndicatorComponent fitted) =>
        {
            if (SkeletonHierarchy.IsAlive(fitted.Machine) && !CarFixtureSystem.Loose(fitted.Machine) && aboard(fitted.Machine))
                ahead = Vector3.Transform(-Vector3.UnitZ, back * fitted.Machine.Get<TransformComponent>().Rotation);
        });
        Vector3 way = ahead ?? Vector3.Transform(Vector3.UnitZ, back * chair.Get<TransformComponent>().Rotation);
        return CardinalSides.Nearest(way with { Y = 0f });
    }

    private void Fit(ref ShipComponent ship, CarLayout layout, Vector3 origin)
    {
        Vector3 side = new(Rules.Side, 0f, Rules.Side), low = layout.Min - side, high = layout.Max + side + Vector3.UnitY * Rules.Headroom;
        (ship.HullCenter, ship.HullSize) = ((low + high) * 0.5f - origin, high - low);
    }

    public Entity Start(Entity craft, Entity chair)
    {
        _spaces.Look();
        int slot = _spaces.Map.Free();
        if (slot < 0) { LogWarning("There is no room for another car."); return Entity.Null; }
        var stands = craft.Get<TransformComponent>();
        int around = _spaces.SlotAt(stands.Position);
        var ship = new ShipComponent { Around = around };
        var first = CarLayout.OfCraft(Core.World, craft, CardinalSide.North);
        var origin = first.Center;
        Fit(ref ship, first, origin);
        var worldOrigin = stands.Position + Vector3.Transform(origin, stands.Rotation).ToDouble();
        var pose = new SpacePose(worldOrigin, stands.Rotation.ToDouble()).Back.Then(new SpacePose(_spaces.Map.Middle(slot), Quaternion<double>.Identity));
        var hull = ship.Hull;
        bool Aboard(Entity e) => _spaces.SlotOf(e) == around && hull.Holds(pose.Of(e.Get<TransformComponent>().Position) - _spaces.Map.Middle(slot), 0.05);
        var forward = Ahead(stands, chair, Aboard);
        ship.Motion = new ShipMotion(worldOrigin - _spaces.Map.Middle(around), stands.Rotation.ToDouble(), default, default, default);
        ship.Since = Core.NetworkMessageManager.Clock.Now.TotalSeconds;

        _spaces.Map.Add(slot);
        var car = Proto.SpawnFromPrototype(MapDocument.SettingsPrototype);
        if (!SkeletonHierarchy.IsAlive(car)) { _spaces.Look(); return Entity.Null; }
        ref var info = ref car.Get<MapInfoComponent>();
        (info.Name, info.AirPressure, info.KillHeight) = ("Car", 0f, 0f);
        AddComponent(car, new SpaceComponent { Slot = slot });
        if (!car.Has<TransformComponent>()) AddComponent(car, new TransformComponent());
        car.Get<TransformComponent>().Position = _spaces.Map.Middle(slot);
        AddComponent(car, ship);
        AddComponent(car, new CarComponent { Grid = craft, Forward = forward });
        AddComponent(car, new CarStateComponent { AwaitingColliders = !Core.IsServer });
        _maps.Adopt(car);
        _spaces.Look();
        _ships.Look();
        _maps.EntitySpawned?.Invoke(car);
        Move(craft, Collect(Aboard), pose);
        return car;
    }

    public void Park(Entity car)
    {
        int slot = car.Get<SpaceComponent>().Slot;
        var (ship, middle) = (car.Get<ShipComponent>(), _spaces.Map.Middle(slot));
        var pose = new SpacePose(-middle, Quaternion<double>.Identity).Then(new SpacePose(_spaces.Map.Middle(ship.Around) + ship.Motion.Position, ship.Motion.Rotation));
        Move(car.Get<CarComponent>().Grid, Collect(e => _spaces.SlotOf(e) == slot), pose);
        _builds.Remove(car);
        DespawnEntity(car);
        _spaces.Look();
        _ships.Look();
    }

    private List<Entity> Collect(Func<Entity, bool> aboard)
    {
        var found = new List<Entity>();
        Core.World.Query(in Loose, (Entity e) => { if (!Carried(e) && aboard(e)) found.Add(e); });
        return found;
    }

    private static bool Carried(Entity e) => e.Has<SeatedComponent>() || (e.Has<ItemPlacementComponent>() && e.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor);

    private void Move(Entity craft, List<Entity> things, in SpacePose pose)
    {
        if ((Core.WorldQuery is ShipWorldQuery ships ? ships.Inner : Core.WorldQuery) is MapCollisionQuery map)
            map.Look();
        Quaternion turn = pose.TurnFloat;
        if (SkeletonHierarchy.IsAlive(craft))
        {
            var tanks = _tanks.Of(craft);
            Take(craft, pose, turn);
            foreach (var tank in tanks) Take(tank, pose, turn);
        }
        foreach (var e in things)
        {
            if (!e.IsAlive()) continue;
            Take(e, pose, turn);
            if (e.Has<ItemPlacementComponent>())
            {
                ref var lies = ref e.Get<ItemPlacementComponent>();
                (lies.Position, lies.Rest, lies.Up) = (pose.Of(lies.Position), pose.Of(lies.Rest), Vector3.Normalize(Vector3.Transform(lies.Up, turn)));
                lies.Revision++;
                DirtyReliable<ItemPlacementComponent>(e);
            }
            if (!e.Has<FloorItemComponent>()) continue;
            ref var falls = ref e.Get<FloorItemComponent>();
            falls.To = new(pose.Of(falls.To.Rest), Vector3.Normalize(Vector3.Transform(falls.To.Up, turn)));
        }
    }

    private void Take(Entity e, in SpacePose pose, Quaternion turn)
    {
        _spaces.Cross(e, pose.Of(e.Get<TransformComponent>().Position), turn);
        DirtyReliable<TransformComponent>(e);
    }
}

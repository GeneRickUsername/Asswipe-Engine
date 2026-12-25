using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Makes blocks with wheels a car as soon as someone sits down on them or stands on them at their console, and blocks again once it stands still, off and empty. A car is
/// a space of its own like a ship, so that all aboard stay where they are in it. Its middle is the centre of mass. Only whoever
/// decides runs this.
/// </summary>
public sealed class CarSpaceSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private CarTankSystem _tanks = default!;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BuiltGridComponent, BlockGridComponent, TransformComponent>();
    private static readonly QueryDescription Sitting = new QueryDescription().WithAll<SeatedComponent, TransformComponent>();
    private static readonly QueryDescription Driving = new QueryDescription().WithAll<MachineOperatorComponent, TransformComponent>();
    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent, SpaceComponent>();
    private static readonly QueryDescription Plugs = new QueryDescription().WithAll<CarPlugComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Loose = new QueryDescription().WithAll<TransformComponent>().WithNone<ParentComponent>()
        .WithAny<ItemComponent, WeaponItemComponent, FloorItemComponent, ArmorPieceComponent, ItemPlacementComponent, ChairComponent, MachineComponent, CombatMovementComponent>();

    /// <summary>Seconds between two looks for someone who sat down.</summary>
    private const float Every = 0.2f;

    /// <summary>What a car's blocks add up to, and where the middle of its space is in its grid.</summary>
    public sealed record Build(CarLayout Layout, Vector3 Origin, CarBody Body, CarStrike Strike);

    private readonly Dictionary<Entity, Build> _builds = new();
    private readonly HashSet<Entity> _changed = [];
    private readonly List<Entity> _scratch = [];
    private float _waited;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -198; // before CarDriveSystem

    private CarRulesPrototype Rules => _tanks.Rules;

    /// <summary>What a car is made of now. Null when nothing is left of it.</summary>
    public Build? BuildOf(Entity car)
    {
        var grid = car.Get<CarComponent>().Grid;
        if (!SkeletonHierarchy.IsAlive(grid) || !grid.Has<BlockGridComponent>()) return null;
        if (_builds.TryGetValue(car, out var known) && !_changed.Remove(grid)) return known;
        var blocks = grid.Get<BlockGridComponent>().Grid;
        if (blocks.BlockCount == 0) return null;
        var layout = CarLayout.Of(blocks, Core.Blocks, car.Get<CarComponent>().Forward);
        var origin = known?.Origin ?? layout.Center;
        if (known != null) Fit(ref car.Get<ShipComponent>(), layout, origin);
        var body = new CarBody(layout, Rules);
        if (known != null) body.Gear.Lift = known.Body.Gear.Lift;
        return _builds[car] = new Build(layout, origin, body, new CarStrike(layout, Rules));
    }

    [Event]
    public void OnBlockChanged(Entity<BuiltGridComponent> ent, ref BlockChangedEvent ev) => _changed.Add(ent.Owner);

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
            if (Under(chair) is var grid && grid != Entity.Null) Start(grid, chair);

        var standing = new List<(Entity Person, Entity Console)>();
        Core.World.Query(in Driving, (Entity e, ref MachineOperatorComponent op) => { if (!e.Has<SeatedComponent>() && Plugged(op.Machine)) standing.Add((e, op.Machine)); });
        foreach (var (person, console) in standing)
            if (Under(person) is var grid && grid != Entity.Null && grid == Under(console)) Start(grid, console);
    }

    /// <summary>Whether a machine can drive the car it stands on.</summary>
    private bool Plugged(Entity machine)
    {
        bool plugged = false;
        if (SkeletonHierarchy.IsAlive(machine) && !CarFixtureSystem.TornOff(machine)) Core.World.Query(in Plugs, (ref MachineIndicatorComponent fitted) => plugged |= fitted.Machine == machine);
        return plugged;
    }

    private bool Done(Entity car)
    {
        if (BuildOf(car) == null) return true;
        if (car.Get<CarStateComponent>() is var state && (state.Still < Rules.ParkAfter || state.Engine.Running)) return false;
        // What lies in a wormhole goes when that closes, but a car is put outside.
        if (_spaces.EntityOf(car.Get<ShipComponent>().Around) is var around && around != Entity.Null && around.Has<WormholeThroatComponent>()) return false;
        int slot = car.Get<SpaceComponent>().Slot;
        bool someone = false;
        Core.World.Query(in Sitting, (Entity e) => someone |= _spaces.SlotOf(e) == slot);
        Core.World.Query(in Driving, (Entity e, ref MachineOperatorComponent op) => someone |= _spaces.SlotOf(e) == slot && Plugged(op.Machine));
        return !someone;
    }

    /// <summary>The grid with wheels something stands on, that isn't a car yet.</summary>
    private Entity Under(Entity chair)
    {
        var at = chair.Get<TransformComponent>().Position;
        int slot = _spaces.SlotAt(at);
        var found = Entity.Null;
        if (_spaces.EntityOf(slot) is var space && space != Entity.Null && space.Has<CarComponent>()) return found;
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            if (found != Entity.Null || !_ships.Decides(e) || _spaces.SlotAt(t.Position) != slot || (t.Position - at).Length > Rules.MostBlocks) return;
            var cell = BlockCell.At(BlockGridSystem.ToGrid(t, at + Vector3.Transform(Vector3.UnitY * 0.1f, t.Rotation).ToDouble()));
            // On a block, or in the cage of one.
            if (g.Grid[cell].IsEmpty && g.Grid[cell.Next(BlockSide.Down)].IsEmpty || !CarLayout.Rolls(g.Grid, Core.Blocks, Rules)) return;
            found = e;
        });
        return found;
    }

    /// <summary>The way it will drive: the way someone at its console looks, or else the one who sits in it.</summary>
    private BlockSide Ahead(in TransformComponent stands, Entity chair, Func<Entity, bool> aboard)
    {
        var back = Quaternion.Conjugate(stands.Rotation);
        Vector3? ahead = null;
        Core.World.Query(in Plugs, (ref MachineIndicatorComponent fitted) =>
        {
            if (SkeletonHierarchy.IsAlive(fitted.Machine) && !CarFixtureSystem.TornOff(fitted.Machine) && aboard(fitted.Machine)) ahead = Vector3.Transform(-Vector3.UnitZ, back * fitted.Machine.Get<TransformComponent>().Rotation);
        });
        Vector3 way = ahead ?? Vector3.Transform(Vector3.UnitZ, back * chair.Get<TransformComponent>().Rotation);
        return BlockSides.Nearest(way with { Y = 0f });
    }

    private void Fit(ref ShipComponent ship, CarLayout layout, Vector3 origin)
    {
        Vector3 side = new(Rules.Side, 0f, Rules.Side), low = layout.Min - side, high = layout.Max + side + Vector3.UnitY * Rules.Headroom;
        (ship.HullCenter, ship.HullSize) = ((low + high) * 0.5f - origin, high - low);
    }

    /// <summary>Gives a grid a space of its own, and takes all that is on it along.</summary>
    public Entity Start(Entity grid, Entity chair)
    {
        _spaces.Look();
        int slot = _spaces.Map.Free();
        if (slot < 0) { LogWarning("There is no room for another car."); return Entity.Null; }
        var stands = grid.Get<TransformComponent>();
        int around = _spaces.SlotAt(stands.Position);
        var ship = new ShipComponent { Around = around };
        var blocks = grid.Get<BlockGridComponent>().Grid;
        var first = CarLayout.Of(blocks, Core.Blocks, BlockSide.North);
        var origin = first.Center;
        Fit(ref ship, first, origin);
        // From the space around it to its own, where its grid lies straight.
        var pose = new SpacePose(BlockGridSystem.ToWorld(stands, origin), stands.Rotation.ToDouble()).Back.Then(new SpacePose(_spaces.Map.Middle(slot), Quaternion<double>.Identity));
        var hull = ship.Hull;
        bool Aboard(Entity e) => _spaces.SlotOf(e) == around && hull.Holds(pose.Of(e.Get<TransformComponent>().Position) - _spaces.Map.Middle(slot), 0.05);
        var forward = Ahead(stands, chair, Aboard);
        ship.Motion = new ShipMotion(BlockGridSystem.ToWorld(stands, origin) - _spaces.Map.Middle(around), stands.Rotation.ToDouble(), default, default, default);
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
        AddComponent(car, new CarComponent { Grid = grid, Forward = forward });
        AddComponent(car, new CarStateComponent());
        _maps.Adopt(car);
        _spaces.Look();
        _ships.Look();
        _maps.EntitySpawned?.Invoke(car);
        Move(grid, Collect(Aboard), pose);
        return car;
    }

    /// <summary>Puts a car's blocks and all that is on them back into the space around it.</summary>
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

    /// <summary>It goes where someone or something else goes.</summary>
    private static bool Carried(Entity e) => e.Has<SeatedComponent>() || e.Has<ItemPlacementComponent>() && e.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor;

    private void Move(Entity grid, List<Entity> things, in SpacePose pose)
    {
        Quaternion turn = pose.TurnFloat;
        if (SkeletonHierarchy.IsAlive(grid))
        {
            var tanks = _tanks.Of(grid);
            Take(grid, pose, turn);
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

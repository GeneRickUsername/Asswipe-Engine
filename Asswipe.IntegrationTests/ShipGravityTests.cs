using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What gravity does to a ship, and what solid things leave of it.</summary>
public sealed class HullContactTests
{
    private const double Step = 1.0 / 60.0;
    private static readonly Vector3D<double> Down = new(0, -9.81, 0);

    [Fact]
    public void AFallingShipFeelsNothingAndAStandingOneItsWeight()
    {
        var falls = new ShipMotion(default, Quaternion<double>.Identity, default, default, default, Down.ToFloat());
        Assert.Equal(-9.81 * 2, falls.After(2).Position.Y, 1e-4);
        Assert.Equal(Vector3.Zero, new TurningFrame(falls.Felt, default).PullAt(default));
        var stands = falls with { Fall = default, Held = -Down.ToFloat() };
        Assert.Equal(-1f, new TurningFrame(stands.Felt, default).PullAt(default).Y, 1e-4f);
    }

    [Fact]
    public void TheGroundTakesAFallAwayAndHoldsWhatLiesOnASlope()
    {
        var normal = Vector3D.Normalize(new Vector3D<double>(0.3, 1, 0));
        var contact = new HullContact(Down * Step, Down);
        contact.Against(normal);
        contact.Rub(0.6, Step);
        Assert.True(contact.Hit);
        Assert.Equal(default, contact.Velocity);
        Assert.Equal(default, contact.Pull);
    }

    [Fact]
    public void WhatSlidesSlowsDownAndWhatRisesIsLetGo()
    {
        var slides = new HullContact(new Vector3D<double>(10, 0, 0) + Down * Step, Down);
        slides.Against(Vector3D<double>.UnitY);
        slides.Rub(0.6, Step);
        Assert.Equal(10 - 0.6 * 9.81 * Step, slides.Velocity.X, 1e-9);
        var rises = new HullContact(new Vector3D<double>(0, 1, 0), -Down);
        rises.Against(Vector3D<double>.UnitY);
        Assert.False(rises.Hit);
    }
}

/// <summary>Tests that run a whole world. There is only one place to look systems up, so nothing else runs meanwhile.</summary>
[CollectionDefinition("World", DisableParallelization = true)]
public sealed class WorldCollection;

/// <summary>The shared systems in one world, without a window: ships and stations over the planet of the Sky map.</summary>
[Collection("World")]
public sealed class ShipGravityTests
{
    private const float Step = 1f / 60f;

    private readonly Core _core = new(server: true);
    private readonly Dictionary<Type, IEntitySystem> _systems = new();
    private readonly List<IEntitySystem> _order;

    public ShipGravityTests()
    {
        _core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes"));
        InjectionContext.SuppressAutoInject = true;
        foreach (var type in typeof(SpaceSystem).Assembly.GetTypes().Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface))
        {
            var system = (IEntitySystem)Activator.CreateInstance(type)!;
            if (system is EntitySystem s) s.Core = _core;
            IoCManager.RegisterInstance(system, type);
            _systems[type] = system;
        }
        InjectionContext.SuppressAutoInject = false;
        foreach (var system in _systems.Values) IoCManager.InjectDependencies(system);
        foreach (var system in _systems.Values) system.Register();
        _order = _systems.Values.Where(s => s.Phase is ExecutionPhase.PrePhysics or ExecutionPhase.Main).OrderBy(s => s.Phase).ThenBy(s => s.Order).ToList();
        Assert.True(Get<MapSystem>().Load("Sky", mapInit: true, out string error), error);
        Run(0.1f);
    }

    private T Get<T>() where T : class, IEntitySystem => (T)_systems[typeof(T)];

    private void Run(float seconds, Action? before = null)
    {
        for (float t = 0; t < seconds; t += Step)
        {
            before?.Invoke();
            foreach (var system in _order) system.Update(Step);
        }
    }

    private int Shuttle(double height)
    {
        int slot = Get<SpaceSystem>().Open("Shuttle", mapInit: true, out string error);
        Assert.True(slot > 0, error);
        Get<ShipSystem>().Set(slot, new ShipMotion(new(0, height, 0), Quaternion<double>.Identity, default, default, default));
        return slot;
    }

    private Vector3 PullAboard(int slot) => Get<GravitySystem>().At(Get<SpaceSystem>().Map.Middle(slot) + new Vector3D<double>(0, 1, 0));

    [Fact]
    public void AShuttleFallsWithItsCrewUntilItsEnginesOrTheGroundHoldIt()
    {
        var ships = Get<ShipSystem>();
        int slot = Shuttle(40);
        Run(1f);
        Assert.InRange(ships.MotionOf(slot)!.Value.Velocity.Y, -10.5, -9);
        Assert.True(PullAboard(slot).Length() < 0.01f, $"falling: {PullAboard(slot)}");

        ships.Set(slot, ships.MotionOf(slot)!.Value with { Velocity = default });
        float weight = Get<GravitySystem>().At(new Vector3D<double>(0, ships.MotionOf(slot)!.Value.Position.Y + 1.4, 0)).Length();
        Run(1f, () => ships.Asked[slot] = (new Vector3(0, weight * TurningFrame.Gravity, 0), default));
        Assert.True(ships.MotionOf(slot)!.Value.Velocity.Length < 0.2, $"it hovers: {ships.MotionOf(slot)}");
        Assert.Equal(-weight, PullAboard(slot).Y, 0.02f);

        Run(6f);
        var lies = ships.MotionOf(slot)!.Value;
        Assert.True(lies.Velocity.Length < 1e-3, $"at {lies}");
        Assert.Equal(Get<GravitySystem>().At(lies.Position + new Vector3D<double>(0, 1.4, 0)).Length(), PullAboard(slot).Length(), 0.005f);
        Run(1f);
        Assert.True((ships.MotionOf(slot)!.Value.Position - lies.Position).Length < 1e-3, "it stays where it landed");

        // It gets off the ground again.
        Run(1f, () => ships.Asked[slot] = (new Vector3(0, 15f, 0), default));
        Assert.True(ships.MotionOf(slot)!.Value.Position.Y > lies.Position.Y + 1);
    }

    [Fact]
    public void TheUpLeverLiftsItOffAPlanet()
    {
        var ships = Get<ShipSystem>();
        int slot = Shuttle(3);
        Run(3f);
        double lay = ships.MotionOf(slot)!.Value.Position.Y;
        int levers = 0;
        Run(2f, () => _core.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (ref MachineControlComponent c) => { if (c.Id == "up") { c.Value = 28f; levers++; } }));
        Assert.True(levers > 0, "it has an up lever");
        Assert.True(ships.MotionOf(slot)!.Value.Position.Y > lay + 3, $"from {lay} to {ships.MotionOf(slot)!.Value.Position.Y}, asked {ships.Asked.GetValueOrDefault(slot)}");
    }

    [Fact]
    public void GravityWeakensWithDistanceAsTheOrbitsSay()
    {
        var field = Get<GravitySystem>().Field;
        var middle = new Vector3D<double>(0, -3055, 0);
        Assert.Equal(1f, field.At(middle + new Vector3D<double>(3000, 0, 0)).Length(), 1e-4f);
        Assert.Equal(0.25f, field.At(middle + new Vector3D<double>(0, 0, 6000)).Length(), 1e-4f);
        Assert.Equal(0.5f, field.At(middle + new Vector3D<double>(0, 0, 1500)).Length(), 1e-4f);
        Assert.True(Get<RailsSystem>().TryRow(0, new ShipMotion(default, Quaternion<double>.Identity, default, default, default), out var row));
        Assert.Equal(9.81 * 3000 * 3000, row.Mu, 1e4);
    }

    [Fact]
    public void AShipThatCoastsIsOnAnOrbitThatItsEnginesChange()
    {
        var (spaces, ships, rails) = (Get<SpaceSystem>(), Get<ShipSystem>(), Get<RailsSystem>());
        int slot = Shuttle(500);
        double from = 3555, round = Math.Sqrt(9.81 * 3000 * 3000 / from);
        ships.Set(slot, ships.MotionOf(slot)!.Value with { Velocity = new(round, 0, 0) });
        // Stepped at first, and then by one row that isn't touched again.
        Run(0.5f);
        var ship = spaces.EntityOf(slot);
        Assert.False(ship.Has<RailsComponent>());
        Assert.True(rails.TryRow(0, ships.MotionOf(slot)!.Value, out var stepped));
        Run(1f);
        Assert.True(ship.Has<RailsComponent>());
        var row = ship.Get<RailsComponent>();
        Assert.False(row.Left);
        // The steps went along the same orbit. The clock of the sky goes by real time, and not by these steps, so only its shape can be compared.
        Assert.Equal(stepped.Orbit.Range.Low, row.Orbit.Range.Low, 0.05);
        Assert.Equal(stepped.Orbit.Range.High, row.Orbit.Range.High, 0.05);
        Assert.True(PullAboard(slot).Length() < 0.001f);
        Run(1f);
        Assert.Equal(row, ship.Get<RailsComponent>());

        // Engines make it another orbit, and it goes on along that.
        double low = row.Orbit.Range.High;
        Run(2f, () => ships.Asked[slot] = (new Vector3(15f, 0, 0), default));
        Assert.True(ship.Get<RailsComponent>().Left);
        Assert.InRange(PullAboard(slot).Length(), 1.4f, 1.6f);
        Run(1.5f);
        Assert.False(ship.Get<RailsComponent>().Left);
        Assert.True(ship.Get<RailsComponent>().Orbit.Range.High > low + 500, $"{low} to {ship.Get<RailsComponent>().Orbit.Range.High}");
    }

    /// <summary>A motion in the map's space that stands still over the moon, this far (m) from its middle on the side of the planet, but for a speed away from it.</summary>
    private ShipMotion ByTheMoon(double far, double away = 0)
    {
        Assert.True(Get<SolarBodySystem>().TryMiddle("Moon", out var moon));
        var moves = Get<RailsSystem>().MotionOf(new RailsComponent { Body = "Moon" }, 0, Vector3.Zero, real: true)!.Value.Velocity;
        var out_ = Vector3D.Normalize(new Vector3D<double>(0, -3055, 0) - moon);
        return new ShipMotion(moon + out_ * far, Quaternion<double>.Identity, moves + out_ * away, default, default);
    }

    [Fact]
    public void AShipPassesToTheMoonAndBack()
    {
        var (spaces, ships, rails) = (Get<SpaceSystem>(), Get<ShipSystem>(), Get<RailsSystem>());
        int slot = Shuttle(500);
        ships.Set(slot, ByTheMoon(8000));
        Run(0.1f);
        int moon = spaces.SlotOf(Get<SolarBodySystem>().PlanetOf("Moon"));
        Assert.True(moon > 0);
        Assert.Equal(moon, ships.Around(slot));
        var there = ships.MotionOf(slot)!.Value;
        Assert.Equal(8000, there.Position.Length, 25.0);
        Assert.True(there.Velocity.Length < 15, $"{there.Velocity}"); // the moon turns under it
        Assert.True(PullAboard(slot).Length() < 0.001f, "nobody aboard feels it");

        // Counted from either space it is the same.
        var back = rails.Carry(rails.Carry(there, moon, 0)!.Value, 0, moon)!.Value;
        Assert.True((back.Position - there.Position).Length < 0.1, $"{back.Position} {there.Position}");
        Assert.True((back.Velocity - there.Velocity).Length < 1e-3, $"{back.Velocity} {there.Velocity}");

        // More than one body pulls it a good deal there, so no single orbit is written down.
        Run(1.5f);
        Assert.False(spaces.EntityOf(slot).Has<RailsComponent>() && !spaces.EntityOf(slot).Get<RailsComponent>().Left);

        // It leaves again, a little farther out than where it came in.
        ships.Set(slot, there with { Position = there.Position * (9000 / there.Position.Length) });
        Run(0.1f);
        Assert.Equal(moon, ships.Around(slot));
        ships.Set(slot, there with { Position = there.Position * (9400 / there.Position.Length) });
        Run(0.1f);
        Assert.Equal(0, ships.Around(slot));
        Assert.True(Get<SolarBodySystem>().TryMiddle("Moon", out var middle));
        Assert.Equal(9400, (ships.MotionOf(slot)!.Value.Position - middle).Length, 25.0);
    }

    [Fact]
    public void ASatelliteGoesOnRoundTheMoon()
    {
        var (spaces, ships, rails) = (Get<SpaceSystem>(), Get<ShipSystem>(), Get<RailsSystem>());
        int slot = Shuttle(500);
        Assert.True(rails.TryRow(0, ByTheMoon(8000), out var row));
        Assert.Equal("Moon", row.Body);
        row.Velocity = Vector3D.Normalize(Vector3D.Cross(Vector3D<double>.UnitY, row.Position)) * Math.Sqrt(row.Mu / row.Position.Length);
        // The same, written down round the planet.
        Assert.True(Get<SolarBodySystem>().TrySky(out var system, out _, out _));
        int planet = system.IndexOf("Planet"), moon = system.IndexOf("Moon");
        var round = row with
        {
            Body = "Planet", Mu = system.Bodies[planet].Mu * 1e9, Position = row.Position + system.Between(planet, moon, row.Since),
            Velocity = row.Velocity + system.At(moon, row.Since).Velocity - system.At(planet, row.Since).Velocity
        };
        var satellite = spaces.EntityOf(slot);
        satellite.Add(round);
        Run(0.1f);
        var now = satellite.Get<RailsComponent>();
        Assert.Equal("Moon", now.Body);
        Assert.False(now.Left);
        Assert.Equal(spaces.SlotOf(Get<SolarBodySystem>().PlanetOf("Moon")), ships.Around(slot));
        Assert.Equal(row.Orbit.Range.Low, now.Orbit.Range.Low, 30.0);
        Assert.Equal(row.Orbit.Range.High, now.Orbit.Range.High, 30.0);
        Run(0.5f);
        Assert.Equal(now, satellite.Get<RailsComponent>());
    }

    [Fact]
    public void EveryBodyPullsWhicheverOneCountsAsTheMiddle()
    {
        Assert.True(Get<SolarBodySystem>().TrySky(out var system, out double time, out _));
        int planet = system.IndexOf("Planet"), moon = system.IndexOf("Moon");
        var between = system.Between(planet, moon, time);
        var from = between * 0.86;
        Vector3D<double> Pull(int body, Vector3D<double> at) => system.Pull(body, at) + system.Others(body, time).At(at);
        var path = system.OrbitOf(moon);
        var falls = between * (-path.Mu / Math.Pow(between.Length, 3));
        Assert.True((Pull(planet, from) - Pull(moon, from - between) - falls).Length < 1e-9);
    }

    [Fact]
    public void WhatIsLetGoInSpaceStaysBesideItsShip()
    {
        var (field, rails) = (Get<GravitySystem>().Field, Get<RailsSystem>());
        var ship = new ShipMotion(new(0, 1500, 0), Quaternion<double>.Identity, new(100, 0, 60), default, default);
        var (at, velocity) = (ship.Position, ship.Velocity);
        for (int i = 0; i < 1200; i++)
        {
            ship = rails.Fly(0, ship, Step);
            velocity += (field.At(at) * TurningFrame.Gravity + field.DriftAt(at, velocity.ToFloat())).ToDouble() * Step;
            at += velocity * Step;
        }
        // The steps of loose things are coarser: half a step of the pull, over 20 s.
        Assert.True((ship.Position - at).Length < 2, $"{(ship.Position - at).Length} m apart");
        Assert.Equal(1f, field.At(new Vector3D<double>(0, -55, 0)).Length(), 1e-6f);
    }

    [Fact]
    public void WhatIsOpenAboardHasTheAirOutside()
    {
        var (air, spaces) = (Get<AirSystem>(), Get<SpaceSystem>());
        int slot = Shuttle(20);
        Get<ShipSystem>().Look();
        var aboard = spaces.Map.Middle(slot) + new Vector3D<double>(0, 1, 0);
        Assert.Equal(air.AirAt(new Vector3D<double>(0, 21, 0)).Pressure, air.AirAt(aboard).Pressure, 0.01f);
        Assert.InRange(air.AirAt(aboard).Pressure, 50f, 102f);
        Get<ShipSystem>().Set(slot, new ShipMotion(new(0, 2500, 0), Quaternion<double>.Identity, default, default, default));
        Assert.True(air.AirAt(aboard).IsVacuum);
    }

    [Fact]
    public void TheSeaIsSeenFromAboard()
    {
        var (sea, spaces, ships) = (Get<SeaSystem>(), Get<SpaceSystem>(), Get<ShipSystem>());
        int slot = Shuttle(500);
        ships.Set(slot, ships.MotionOf(slot)!.Value with { Rotation = Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitZ, Math.PI / 2) });
        var aboard = spaces.Map.Middle(slot) + new Vector3D<double>(0, 1, 0);
        Assert.True(ships.Between(slot, 0, out var pose));
        var outside = sea.At(pose.Of(aboard), true);
        var seen = sea.SeenFrom(aboard, true);
        Assert.NotNull(outside);
        Assert.NotNull(seen);
        Assert.Null(sea.At(aboard, true)); // it is in another space
        Assert.Equal(outside.Value.Planet, seen.Value.Planet);
        Assert.Equal(outside.Value.Over, seen.Value.Over, 0.01f);
        // The ship lies on its side, so up is to its side.
        Assert.True((seen.Value.Up - Vector3.UnitX).Length() < 0.01f, $"{seen.Value.Up}");
        Assert.Equal(outside, sea.SeenFrom(pose.Of(aboard), true));
    }

    /// <summary>A shuttle upright this far (m) under the still water of the deep sea.</summary>
    private int Sunken(float under, Vector3 velocity = default)
    {
        var planet = Get<GroundSystem>().Nearest(default, out var frame);
        var settings = planet.Get<PlanetComponent>();
        var ground = Get<GroundSystem>().Of(settings);
        double level = SeaSystem.Level(settings);
        var random = new Random(3);
        var deep = Enumerable.Range(0, 2000).Select(_ => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5))).MinBy(way => ground.HeightOf(way));
        Assert.True(level - settings.Radius - ground.HeightOf(deep) > under + 10, "the sea isn't deep");
        int slot = Shuttle(500);
        var turn = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, Vector3.Normalize(frame.OutWay(deep).ToFloat())).ToDouble();
        Get<ShipSystem>().Set(slot, new ShipMotion(frame.Out(deep * (level - under)), turn, Vector3D.Transform(velocity.ToDouble(), turn), default, default));
        return slot;
    }

    private Vector3D<double> In(int slot, double x, double y, double z) => Get<SpaceSystem>().Map.Middle(slot) + new Vector3D<double>(x, y, z);

    private Entity Closed(int slot, out BlockGrid grid)
    {
        grid = Blocks.Grid(Blocks.Box(2, 2, 2));
        return _core.World.Create(new TransformComponent { Position = In(slot, -2, 0.2, -2), Rotation = Quaternion.Identity, Scale = Vector3.One }, new BlockGridComponent { Grid = grid });
    }

    [Fact]
    public void WaterComesInWhereAShipIsOpen()
    {
        var (sea, air) = (Get<SeaSystem>(), Get<AirSystem>());
        int slot = Sunken(8, new Vector3(0, 0, -6));
        Assert.True(Get<ShipSystem>().Between(slot, 0, out var pose));
        var at = In(slot, 0, 1.5, 0);
        var (outside, aboard) = (sea.At(pose.Of(at), false)!.Value, sea.Into(at, false)!.Value);
        Assert.Equal(-6.5f, aboard.Over, 0.05f);
        Assert.True((aboard.Up - Vector3.UnitY).Length() < 0.01f, $"{aboard.Up}");
        // It goes by as fast as the ship moves through it.
        var flow = Vector3.Transform(outside.Speed, Quaternion.Conjugate(pose.TurnFloat));
        Assert.True((aboard.Speed - flow - new Vector3(0, 0, 6)).Length() < 0.01f, $"{aboard.Speed}, a current of {flow}");
        Assert.Contains(FluidContainersComponent.Water, air.AirAt(at).Gases!.Keys);
        // Things there float as they do outside.
        var near = sea.NearInto(at, 1f, false)!.Value.At(at, false);
        Assert.Equal(aboard.Over, near.Over, 0.01f);
        Assert.True((aboard.Speed - near.Speed).Length() < 0.01f);
    }

    [Fact]
    public void AClosedRoomStaysDryUntilItIsHoled()
    {
        var sea = Get<SeaSystem>();
        int slot = Sunken(8);
        var room = Closed(slot, out _);
        var inside = In(slot, 0, 1.7, 0);
        Assert.Null(sea.Into(inside, true));
        Assert.Null(sea.NearInto(inside, 1f, true));
        Assert.NotNull(sea.Into(In(slot, 0, 1.7, 3.5), true));
        // Feet that are a little in the floor count as on it.
        Assert.Null(sea.Into(In(slot, 0, 1.19, 0), true));
        Assert.True(Get<BlockGridSystem>().Break(room, new BlockCell(0, 1, 1)));
        // Nobody passes events on in this world.
        var changed = new BlockChangedEvent();
        Get<ShelterSystem>().OnBlockChanged(new Entity<BlockGridComponent>(room), ref changed);
        Assert.NotNull(sea.Into(inside, true));
    }

    [Fact]
    public void WhoIsLooseAboardSwimsAndIsLeftBehind()
    {
        var ships = Get<ShipSystem>();
        int slot = Sunken(12);
        var motion = ships.MotionOf(slot)!.Value;
        Entity Someone() => _core.World.Create(new TransformComponent { Position = In(slot, 0, 0.01, 1), Rotation = Quaternion.Identity, Scale = Vector3.One }, new CombatMovementComponent { Grounded = true, Mode = MovementMode.Free });
        var swims = Someone();
        Run(0.3f, () => ships.Set(slot, motion));
        Assert.Equal(MovementMode.Swim, swims.Get<CombatMovementComponent>().Mode);
        Assert.Equal(slot, Get<SpaceSystem>().SlotOf(swims));

        // The ship drives on, and the water in it stays where it is.
        var ahead = Vector3D.Transform(new Vector3D<double>(0, 0, -6), motion.Rotation);
        Run(3f, () => ships.Set(slot, motion = motion with { Velocity = ahead, Position = motion.Position + ahead * Step }));
        var left = swims.Get<CombatMovementComponent>();
        Assert.Equal(0, Get<SpaceSystem>().SlotOf(swims));
        Assert.Equal(MovementMode.Swim, left.Mode);
        Assert.True(left.Velocity.Length() < 3f, $"{left.Velocity}");

        // In a closed room they walk.
        Closed(slot, out _);
        var walks = _core.World.Create(new TransformComponent { Position = In(slot, 0, 1.21, 0), Rotation = Quaternion.Identity, Scale = Vector3.One }, new CombatMovementComponent { Grounded = true, Mode = MovementMode.Free });
        motion = motion with { Velocity = default };
        Run(0.3f, () => ships.Set(slot, motion));
        Assert.NotEqual(MovementMode.Swim, walks.Get<CombatMovementComponent>().Mode);
    }

    [Fact]
    public void AnOpenShipDrivesThroughTheAir()
    {
        var (ships, stream) = (Get<ShipSystem>(), Get<AirstreamSystem>());
        int slot = Shuttle(60);
        void Fly(double height, float speed) { ships.Set(slot, new ShipMotion(new(0, height, 0), Quaternion<double>.Identity, new(0, 0, -speed), default, default)); stream.Update(1f); }
        Fly(60, 30);
        // Through the open window of the front it blows from ahead, and not behind the nose.
        Vector3 push = stream.PushAt(In(slot, 0, 1.7, 0), Vector3.Zero);
        Assert.InRange(push.Z, 2f, 8f);
        Assert.True(MathF.Abs(push.X) + MathF.Abs(push.Y) < 0.01f, $"{push}");
        Assert.Equal(Vector3.Zero, stream.PushAt(In(slot, 0, 0.5, 0), Vector3.Zero));
        // Whoever goes along with the air already feels none, and neither does anyone outside.
        Assert.True(stream.PushAt(In(slot, 0, 1.7, 0), new Vector3(0, 0, 30)).Length() < 0.01f);
        Assert.Equal(Vector3.Zero, stream.PushAt(new Vector3D<double>(0, 60, 0), Vector3.Zero));
        Fly(60, 0);
        Assert.Equal(Vector3.Zero, stream.PushAt(In(slot, 0, 1.7, 0), Vector3.Zero));
        Fly(200000, 30);
        Assert.Equal(Vector3.Zero, stream.PushAt(In(slot, 0, 1.7, 0), Vector3.Zero));
        // Under water it is the water that does it.
        int sunken = Sunken(8, new Vector3(0, 0, -30));
        Assert.Equal(Vector3.Zero, stream.PushAt(In(sunken, 0, 1.7, 0), Vector3.Zero));
    }

    [Fact]
    public void ShoresAreFoundFromAboard()
    {
        const float reach = 350f;
        var (sea, spaces, ships) = (Get<SeaSystem>(), Get<SpaceSystem>(), Get<ShipSystem>());
        int slot = Shuttle(500);
        var middle = spaces.Map.Middle(slot);
        // Just over the water, lying on its side.
        var over = sea.SeenFrom(middle, false);
        Assert.NotNull(over);
        ships.Set(slot, ships.MotionOf(slot)!.Value with { Position = new(0, 500 - over.Value.Over + 5, 0), Rotation = Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitZ, Math.PI / 2) });
        Assert.True(ships.Between(slot, 0, out var pose));
        Assert.Null(sea.ShapeAt(middle, reach));
        var found = sea.ShapeFrom(middle, reach, out var toSea);
        Assert.NotNull(found);
        Assert.Equal(over.Value.Planet, found.Value.Planet);
        Assert.Equal(pose, toSea);
        // What is heard there is as far away from aboard as it is outside, and still air to come through.
        var ear = toSea.Of(middle);
        var shore = found.Value.Place(found.Value.WayTo(ear), 0) + new Vector3D<double>(200, 0, 0);
        var heard = toSea.Back.Of(shore);
        Assert.Equal((shore - ear).Length, (heard - middle).Length, 1e-3);
        Assert.Equal(slot, spaces.SlotAt(heard));
        Assert.False(Get<AirSystem>().AirAt(heard).IsVacuum);
        // Outside nothing changes, and high up there is none.
        Assert.NotNull(sea.ShapeFrom(ear, reach, out var same));
        Assert.Equal(SpacePose.Same, same);
        ships.Set(slot, ships.MotionOf(slot)!.Value with { Position = new(0, 5000, 0) });
        Assert.Null(sea.ShapeFrom(middle, reach, out _));
    }

    [Fact]
    public void AStationsGridKnowsTheAirOutside()
    {
        var stamp = Get<LevelStampSystem>().Make(new LevelStampComponent { Level = "Station", On = "Planet", Latitude = 40, Longitude = 90, Height = 5 }, new TransformComponent(), mapInit: true, out string error);
        Assert.True(stamp != Entity.Null, error);
        Run(0.6f);
        int slot = stamp.Get<LevelStampStateComponent>().Slot;
        float outside = 0f;
        _core.World.Query(new QueryDescription().WithAll<BlockAirComponent, TransformComponent>(), (ref BlockAirComponent a, ref TransformComponent t) => { if (Get<SpaceSystem>().SlotAt(t.Position) == slot) outside = a.OutsidePressure; });
        Assert.InRange(outside, 50f, 102f);
    }

    [Fact]
    public void ARingSpinsEvenWhereItIsOnlyPutDown()
    {
        var stamp = Get<LevelStampSystem>().Make(new LevelStampComponent { Level = "Ring" }, new TransformComponent { Position = new(0, 2000, 0), Rotation = Quaternion.Identity, Scale = Vector3.One }, mapInit: true, out string error);
        Assert.True(stamp != Entity.Null, error);
        Run(0.5f);
        int slot = stamp.Get<LevelStampStateComponent>().Slot;
        Vector3 pull = Get<GravitySystem>().At(Get<SpaceSystem>().Map.Middle(slot) + new Vector3D<double>(0, 0, 100));
        Assert.True(slot > 0);
        Assert.InRange(pull.Z, 0.98f, 1.03f);
        Assert.Equal(-0.352f, pull.Y, 0.01f); // held up over the planet, so its pull is felt too
    }
}

using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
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

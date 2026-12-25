using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Data.Building;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>The ready-made buggy on a server: a player fills it up, sits down, drives off and gets out again.</summary>
[Collection(OnlineCollection.Name)]
public sealed class BuggyOnlineTests(OnlineServer online)
{
    private uint _sequence;

    private Entity Only<T>()
    {
        var found = Entity.Null;
        online.Core.World.Query(new QueryDescription().WithAll<T>(), (Entity e) => found = e);
        return found;
    }

    /// <summary>The one of its kind that stands on the buggy: there may be others about.</summary>
    /// <summary>The machines and chairs other tests have left standing would be in the way, and one of them leaves the player afloat, partly in the floor.</summary>
    private readonly int _cleared = Clear(online);

    private static int Clear(OnlineServer online)
    {
        var left = new List<Entity>();
        online.Core.World.Query(new QueryDescription().WithAll<TransformComponent>().WithAny<MachineComponent, ChairComponent>().WithNone<ParentComponent>(), (Entity e) => left.Add(e));
        foreach (var e in left) online.Core.World.Destroy(e);
        ref var stands = ref online.Player.Get<TransformComponent>();
        if (online.Core.WorldQuery.RaycastWorld(stands.Position + Vector3D<double>.UnitY * 1.5, -Vector3.UnitY, 3f, out var floor))
            stands.Position = stands.Position with { Y = stands.Position.Y + 1.5 - floor.Distance };
        stands.Rotation = Quaternion.Identity;
        return left.Count;
    }

    private Entity On<T>(Entity buggy, float x = 1.5f)
    {
        var (found, middle) = (Entity.Null, buggy.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(x, 1f, 2f), buggy.Get<TransformComponent>().Rotation).ToDouble());
        online.Core.World.Query(new QueryDescription().WithAll<T, TransformComponent>(), (Entity e, ref TransformComponent t) => { if ((t.Position - middle).Length < 1.5) found = e; });
        return found;
    }

    private void At(Entity machine, string? grab = null, float target = 0f, string? foot = null) => online.Send(new MachineInputMessage
    {
        MachineNetId = online.IdOf(machine), Sequence = ++_sequence, Target = target,
        Grab = Index(machine, grab), Hover = Index(machine, grab), Held = -1, Foot = Index(machine, foot),
    });

    private sbyte Index(Entity machine, string? id)
    {
        sbyte found = -1;
        online.Core.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (ref MachineControlComponent c) => { if (id != null && c.Machine == machine && c.Id == id) found = (sbyte)c.Index; });
        return found;
    }

    private static string Told(Entity car) => car.Get<CarComponent>() is var c ? $"speed {c.Speed}, steer {c.Steer}, revs {c.Revs}, gas {c.Gas}, {car.Get<ShipComponent>().Motion}" : "";

    [Fact]
    public void APlayerFillsUpTheBuggyAndDrivesIt()
    {
        // The floor here is in space, long from west to east, and needs a pull. The buggy drives east.
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        try { Drive(online.Spawn("Buggy", new Vector3(14f, 0.1f, -1.5f))); }
        finally { online.Core.World.Destroy(pull); }
    }

    /// <summary>The ready-made ones without wheels get up when their engine starts, go where they are driven, and lie down again to be parked.</summary>
    [Theory]
    [InlineData("TrackedBuggy", 2.5f, 0f)]
    [InlineData("MechWalker", 2.5f, 0.6f)]
    [InlineData("HoverBuggy", 1.5f, 0.6f)]
    public void TreadsLegsAndPadsCarryAPlayer(string kind, float middle, float raises)
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        var built = Entity.Null;
        var parts = new List<Entity>();
        var stood = online.Player.Get<TransformComponent>();
        try
        {
            built = online.Spawn(kind, new Vector3(4f, 0.3f, -middle));
            built.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2f);
            var tanks = online.System<CarTankSystem>();
            Assert.True(online.Until(() => tanks.Of(built).Count == 1), "no tank");
            var tank = tanks.Of(built)[0];
            var vessel = tank.Get<FluidVesselComponent>();
            vessel.Litres = new() { ["Gasoline"] = 10.0 };
            tank.Set(vessel);
            var (chair, console) = (Entity.Null, Entity.Null);
            Assert.True(online.Until(() => (chair = On<ChairComponent>(built, middle)) != Entity.Null && (console = On<BoardComponent>(built, middle)) != Entity.Null), "no seat or console");
            parts.AddRange([tank, chair, console]);

            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(0f, 0f, 0.5f), built.Get<TransformComponent>().Rotation).ToDouble();
            online.Run(3);
            online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
            Assert.True(online.Until(() => online.Player.Has<SeatedComponent>()), "didn't sit");
            var car = Entity.Null;
            Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
            online.Run(60);
            double low = car.Get<ShipComponent>().Motion.Position.Y;

            At(console);
            Assert.True(online.Until(() => online.Player.Has<MachineOperatorComponent>()), "didn't get to the console");
            for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
            At(console);
            Assert.True(online.Until(() => car.Get<CarComponent>().Revs > 500f), "the engine didn't start");
            online.Run(180);
            Assert.InRange(car.Get<ShipComponent>().Motion.Position.Y - low, raises - 0.15, raises + 0.6);

            var from = car.Get<ShipComponent>().Motion.Position;
            for (int i = 0; i < 90; i++) { At(console, null, 0f, "gas"); online.Run(1); }
            Assert.True(car.Get<CarComponent>().Speed > 1.5f, Told(car));
            Assert.True((car.Get<ShipComponent>().Motion.Position - from).Length > 1.0, Told(car));
            for (int i = 0; i < 240 && MathF.Abs(car.Get<CarComponent>().Speed) > 0.05f; i++) { At(console, null, 0f, "brake"); online.Run(1); }
            Assert.True(MathF.Abs(car.Get<CarComponent>().Speed) < 0.2f, Told(car));

            for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
            At(console);
            Assert.True(online.Until(() => car.Get<CarComponent>().Revs == 0f), "the engine didn't stop");
            online.Send(new MachineInputMessage { Sequence = ++_sequence, Grab = -1, Hover = -1, Held = -1, Foot = -1 });
            online.Send(new ChairUseMessage { Chair = 0 });
            Assert.True(online.Until(() => !online.Player.Has<SeatedComponent>()), "didn't get out");
            Assert.True(online.Until(() => !car.IsAlive() && built.IsAlive()), "it wasn't parked");
        }
        finally
        {
            foreach (var e in parts.Append(built).Append(pull)) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Set(stood);
        }
    }

    /// <summary>Over the deep sea of a planet, with its waves, it hovers on the water, and floats when its engine stops.</summary>
    [Fact]
    public void PadsHoverOnTheSea()
    {
        var stood = online.Player.Get<TransformComponent>();
        var settings = new PlanetComponent { Radius = 3000f, MaxElevationInMeters = 100f, WaterLevelRatio = 0.6f, TectonicPointCount = 12, PlateCellCount = 500, Seed = 3 };
        var ground = online.System<GroundSystem>().Of(settings);
        double level = SeaSystem.Level(settings);
        var random = new Random(3);
        var deep = Enumerable.Range(0, 2000).Select(_ => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5))).MinBy(way => ground.HeightOf(way));
        Assert.True(level - settings.Radius - ground.HeightOf(deep) > 5.0, "the sea isn't deep");
        // The planet is turned and put so that this place of its sea is a little under the buggy.
        var turn = FabrikSolver.FromToRotation(deep.ToFloat(), Vector3.UnitY);
        Vector3 aside = new(400f, 0f, 0f);
        var sea = stood.Position + aside.ToDouble();
        var planet = online.Core.World.Create(new TransformComponent { Position = sea - Vector3D.Transform(deep, turn.ToDouble()) * level, Rotation = turn, Scale = Vector3.One }, settings, new OceanComponent());
        var made = new List<Entity> { planet };
        try
        {
            online.Run(2);
            var spaces = online.System<SpaceSystem>();
            var around = spaces.Map.Middle(spaces.SlotAt(sea));
            double Over(Entity car) => online.System<SeaSystem>().At(car.Get<ShipComponent>().Motion.Position + around, waves: true)!.Value.Over;
            var buggy = online.Spawn("HoverBuggy", aside + new Vector3(-1.5f, 0.5f, -2f));
            made.Add(buggy);
            var tanks = online.System<CarTankSystem>();
            Assert.True(online.Until(() => tanks.Of(buggy).Count == 1 && !buggy.Has<AssemblyComponent>()), "no tank");
            var tank = tanks.Of(buggy)[0];
            var vessel = tank.Get<FluidVesselComponent>();
            vessel.Litres = new() { ["Gasoline"] = 10.0 };
            tank.Set(vessel);
            var (chair, console) = (On<ChairComponent>(buggy), On<BoardComponent>(buggy));
            made.AddRange([tank, chair, console]);

            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 0.5);
            online.Run(1);
            online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
            Assert.True(online.Until(() => online.Player.Has<SeatedComponent>()), "didn't sit");
            var car = Entity.Null;
            Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
            made.Add(car);
            online.Run(400);
            Assert.True(car.IsAlive(), "it is gone");
            Assert.InRange(Over(car), -1.5, 1.5);

            // With its engine on it gets up on its pads.
            double floats = 0.0, hovers = 0.0;
            for (int i = 0; i < 120; i++) { online.Run(1); floats += Over(car) / 120; }
            var body = online.System<CarSpaceSystem>().BuildOf(car)!.Body;
            At(console);
            Assert.True(online.Until(() => online.Player.Has<MachineOperatorComponent>()), "didn't get to the console");
            for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
            At(console);
            Assert.True(online.Until(() => car.Get<CarComponent>().Revs > 500f), "the engine didn't start");
            online.Run(240);
            for (int i = 0; i < 120; i++) { online.Run(1); hovers += Over(car) / 120; }
            Assert.True(body.Gear.Floats, Told(car));
            Assert.InRange(hovers - floats, 0.8, 1.7);
            Assert.True(Vector3.Transform(Vector3.UnitY, car.Get<ShipComponent>().Motion.Rotation.ToFloat()).Y > 0.9f, Told(car));
        }
        finally
        {
            online.Send(new MachineInputMessage { Sequence = ++_sequence, Grab = -1, Hover = -1, Held = -1, Foot = -1 });
            online.Send(new ChairUseMessage { Chair = 0 });
            online.Until(() => !online.Player.Has<SeatedComponent>());
            foreach (var e in made) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Set(stood);
            // The next one shall not be stood up by the pull of a planet that is gone.
            online.Run(3);
        }
    }

    /// <summary>A buggy goes down in the sea with a player in its seat. Who unbuckles there swims, and doesn't walk about on it.</summary>
    [Fact]
    public void WhoUnbucklesUnderWaterSwims()
    {
        var stood = online.Player.Get<TransformComponent>();
        var settings = new PlanetComponent { Radius = 3000f, MaxElevationInMeters = 100f, WaterLevelRatio = 0.6f, TectonicPointCount = 12, PlateCellCount = 500, Seed = 3 };
        var ground = online.System<GroundSystem>().Of(settings);
        double level = SeaSystem.Level(settings);
        var random = new Random(3);
        var deep = Enumerable.Range(0, 2000).Select(_ => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5))).MinBy(way => ground.HeightOf(way));
        var turn = FabrikSolver.FromToRotation(deep.ToFloat(), Vector3.UnitY);
        Vector3 aside = new(400f, 0f, 0f);
        // The water is 6 m over the buggy.
        var planet = online.Core.World.Create(new TransformComponent { Position = stood.Position + new Vector3D<double>(400, 6, 0) - Vector3D.Transform(deep, turn.ToDouble()) * level, Rotation = turn, Scale = Vector3.One }, settings, new OceanComponent());
        var made = new List<Entity> { planet };
        try
        {
            online.Run(2);
            var buggy = online.Spawn("Buggy", aside + new Vector3(-1.5f, 0f, -2f));
            made.Add(buggy);
            var tanks = online.System<CarTankSystem>();
            Assert.True(online.Until(() => tanks.Of(buggy).Count == 1 && !buggy.Has<AssemblyComponent>()), "no tank");
            var chair = On<ChairComponent>(buggy);
            made.AddRange([tanks.Of(buggy)[0], chair, On<BoardComponent>(buggy)]);
            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 0.5);
            online.Run(1);
            online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
            Assert.True(online.Until(() => online.Player.Has<SeatedComponent>()), "didn't sit");
            var car = Entity.Null;
            Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
            made.Add(car);
            online.Run(20);
            Assert.Equal(MovementMode.Sit, online.Player.Get<CombatMovementComponent>().Mode);
            var spaces = online.System<SpaceSystem>();
            Assert.Equal(car.Get<SpaceComponent>().Slot, spaces.SlotOf(online.Player));
            Assert.True(online.System<SeaSystem>().Into(online.Player.Get<TransformComponent>().Position, true) is { Over: < -2f }, "no water got in");

            online.Send(new ChairUseMessage { Chair = 0 });
            Assert.True(online.Until(() => !online.Player.Has<SeatedComponent>()), "didn't get out");
            online.Run(10);
            Assert.Equal(MovementMode.Swim, online.Player.Get<CombatMovementComponent>().Mode);
        }
        finally
        {
            online.Send(new ChairUseMessage { Chair = 0 });
            online.Until(() => !online.Player.Has<SeatedComponent>());
            foreach (var e in made) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Set(stood);
            online.Run(3);
        }
    }

    /// <summary>Someone who lies in front of it is in its box as it drives over them, but not aboard. On top of it they are.</summary>
    [Fact]
    public void WhoItDrivesOverStaysOnTheGround()
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        var (person, car, made) = (Entity.Null, Entity.Null, new List<Entity>());
        var stood = online.Player.Get<TransformComponent>();
        try
        {
            var buggy = online.Spawn("Buggy", new Vector3(10f, 0.1f, -1.5f));
            made.Add(buggy);
            var chair = Entity.Null;
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && (chair = On<ChairComponent>(buggy)) != Entity.Null), "no seat");
            made.AddRange([chair, On<BoardComponent>(buggy)]);
            car = online.System<CarSpaceSystem>().Start(buggy, chair);
            made.Add(car);
            var (ships, spaces) = (online.System<ShipSystem>(), online.System<SpaceSystem>());
            int slot = car.Get<SpaceComponent>().Slot;
            online.Run(2);
            person = online.System<MapSystem>().SpawnCharacter("ArmoredFoe", stood.Position, 0f, false);
            Assert.True(ships.Between(slot, ships.Around(slot), out var pose));
            var middle = pose.Of(spaces.Map.Middle(slot));
            if (!person.Has<HitReactionComponent>()) person.Add(new HitReactionComponent());
            person.Get<HitReactionComponent>().KnockedDown = true;

            person.Get<TransformComponent>().Position = middle with { Y = stood.Position.Y };
            online.Run(3);
            Assert.NotEqual(slot, spaces.SlotOf(person));

            person.Get<TransformComponent>().Position = pose.Of(chair.Get<TransformComponent>().Position + new Vector3D<double>(0, 0.1, 0));
            online.Run(1);
            Assert.Equal(slot, spaces.SlotOf(person));
        }
        finally
        {
            if (person != Entity.Null) online.Core.World.Destroy(person);
            foreach (var e in made) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Core.World.Destroy(pull);
            online.Player.Set(stood);
            online.Run(3);
        }
    }

    /// <summary>Nobody has to sit: standing on it at the console does too, and it starts on what is in it.</summary>
    [Fact]
    public void SomeoneStandingAtItsConsoleDrivesItToo()
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        try
        {
            var buggy = online.Spawn("Buggy", new Vector3(14f, 0.1f, -1.5f));
            Entity console = Entity.Null, car = Entity.Null;
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && online.System<CarTankSystem>().Of(buggy).Count == 1 && (console = On<BoardComponent>(buggy)) != Entity.Null), "no console");
            online.Run(5);
            online.Player.Get<TransformComponent>().Position = console.Get<TransformComponent>().Position + new Vector3D<double>(0.0, 0.05, 0.75);
            for (int i = 0; i < 60 && car == Entity.Null; i++) { At(console, "start", 0.012f); online.Run(1); car = Only<CarComponent>(); }
            Assert.True(car != Entity.Null, "it is no car");
            Assert.False(online.Player.Has<SeatedComponent>());
            for (int i = 0; i < 10; i++) { At(console); online.Run(1); }
            Assert.True(online.Until(() => car.Get<CarComponent>().Revs > 500f), "the engine didn't start");
            float most = 0f;
            for (int i = 0; i < 60; i++) { At(console, null, 0f, "gas"); online.Run(1); most = MathF.Max(most, car.Get<CarComponent>().Speed); }
            Assert.True(most > 1f, Told(car));

            for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
            online.Send(new MachineInputMessage { Sequence = ++_sequence, Grab = -1, Hover = -1, Held = -1, Foot = -1 });
            Assert.True(online.Until(() => !car.IsAlive(), 30), $"it wasn't parked: {(car.IsAlive() ? Told(car) : "")}, {online.Player.Get<TransformComponent>().Position}");
        }
        finally { online.Core.World.Destroy(pull); }
    }

    /// <summary>Let down on its back its seat and console carry it, and whoever unbuckles gets up beside it. Dropped hard, they come off.</summary>
    [Theory]
    [InlineData(2.1f, false)]
    [InlineData(6f, true)]
    public void OnItsBackItLiesOnItsSeatAndConsole(float height, bool breaks)
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        var made = new List<Entity> { pull };
        var stood = online.Player.Get<TransformComponent>();
        double floor = stood.Position.Y;
        try
        {
            var buggy = online.Spawn("Buggy", new Vector3(14f, 0.1f, -1.5f));
            buggy.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2f);
            made.Add(buggy);
            var (chair, console) = (Entity.Null, Entity.Null);
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && (chair = On<ChairComponent>(buggy)) != Entity.Null && (console = On<BoardComponent>(buggy)) != Entity.Null), "no seat or console");
            made.AddRange([chair, console, .. online.System<CarTankSystem>().Of(buggy)]);
            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(0f, 0f, 0.5f), buggy.Get<TransformComponent>().Rotation).ToDouble();
            online.Run(1);
            online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
            Assert.True(online.Until(() => online.Player.Has<SeatedComponent>()), "didn't sit");
            var car = Entity.Null;
            Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
            made.Add(car);
            online.Run(60);

            var (ships, spaces) = (online.System<ShipSystem>(), online.System<SpaceSystem>());
            var motion = car.Get<ShipComponent>().Motion;
            var middle = spaces.Map.Middle(car.Get<ShipComponent>().Around);
            var over = motion.Rotation * Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitZ, Math.PI);
            ships.Keep(car, motion with { Position = motion.Position with { Y = floor + height - middle.Y }, Rotation = over, Velocity = default, Turning = default });
            double Lowest(Entity e)
            {
                if (!ships.Between(spaces.SlotOf(e), 0, out var pose)) return double.NaN;
                var t = e.Get<TransformComponent>();
                return online.System<CarFixtureSystem>().PointsOf(e, under: true).Min(p => pose.Of(t.Position + Vector3.Transform(p, t.Rotation).ToDouble()).Y) - floor;
            }
            double low = double.PositiveInfinity;
            for (int i = 0; i < 360; i++) { online.Run(1); low = Math.Min(low, Math.Min(Lowest(chair), Lowest(console))); }
            string told = $"lowest {low}, chair {chair.Get<BoltedComponent>().Integrity} at {Lowest(chair)}, console {console.Get<BoltedComponent>().Integrity} at {Lowest(console)}, {(car.IsAlive() ? Told(car) : "parked")}";
            Assert.True(low > -0.12, told);
            var blocks = buggy.Get<BlockGridComponent>().Grid;
            double worst = CarLayout.Blocks(blocks).Min(b => blocks.IntegrityAt(b.Cell));
            Assert.True(worst > (breaks ? 0.0 : 0.9), $"a block is at {worst}, {told}");
            Assert.InRange(CarLayout.Blocks(blocks).Count(), 20, 40);
            Assert.Equal(breaks, CarFixtureSystem.Loose(chair) || CarFixtureSystem.Loose(console));
            foreach (var part in new[] { chair, console })
                if (CarFixtureSystem.Loose(part))
                {
                    Assert.True(online.Until(() => !part.Has<TumblingComponent>()), "it still tumbles: " + told);
                    Assert.Equal(0, spaces.SlotOf(part));
                    Assert.InRange(Lowest(part), -0.05, 0.3);
                    Assert.True(online.Until(() => online.Seen<BoltedComponent>(online.IdOf(part))?.Broken == true), "nobody was told");
                }

            online.Send(new ChairUseMessage { Chair = 0 });
            Assert.True(online.Until(() => !online.Player.Has<SeatedComponent>()), "didn't get out");
            online.Run(150);
            var now = online.Player.Get<TransformComponent>();
            Assert.True(ships.Between(spaces.SlotOf(online.Player), 0, out var outside));
            var feet = outside.Of(now.Position);
            Vector3 up = Vector3.Transform(Vector3.Transform(Vector3.UnitY, now.Rotation), outside.TurnFloat);
            told = $"feet {feet} over a floor at {floor}, up {up}, {told}";
            Assert.True(Math.Abs(feet.Y - floor) < 0.15 && up.Y > 0.95f, told);
            // A loose seat that lay on them falls down, to the ground or onto the wreck.
            if (!CarFixtureSystem.Loose(chair)) return;
            Assert.True(online.Until(() => !chair.Has<TumblingComponent>()), "it still tumbles: " + told);
            Assert.InRange(Lowest(chair), -0.05, 1.0);
        }
        finally
        {
            online.Send(new ChairUseMessage { Chair = 0 });
            online.Until(() => !online.Player.Has<SeatedComponent>());
            foreach (var e in made) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Set(stood);
            online.Run(3);
        }
    }

    /// <summary>A torch mends a machine up to a point, a sheet makes it whole, and one that came off needs a wrench first.</summary>
    [Fact]
    public void ToolsMendWhatWasHarmed()
    {
        var made = new List<Entity>();
        try
        {
            var machine = online.Spawn("VendingMachine", new Vector3(0f, 0f, -1.2f));
            made.Add(machine);
            online.Run(3);
            var stood = machine.Get<TransformComponent>();
            machine.Add(new BoltedComponent());
            float Left() => machine.Get<BoltedComponent>().Integrity;
            var (center, size) = CarFixtureSystem.BoxOf(machine);
            // Whatever they hold is put to its front until nothing more comes of it.
            void Use(string tool, float most = 30f)
            {
                var held = online.Hold(tool);
                float before = Left();
                // Work that goes wrong costs the sheet.
                for (float t = 0f; t < most && Left() == before; t += 0.1f)
                {
                    if (!held.IsAlive()) held = online.Hold(tool);
                    var at = machine.Get<TransformComponent>();
                    online.Send(new BuildWorkMessage { Held = online.IdOf(held), Item = online.IdOf(machine), Point = at.Position + Vector3.Transform(center, at.Rotation).ToDouble(), Seconds = 0.1f });
                    online.Run(3);
                }
            }
            var fixtures = online.System<CarFixtureSystem>();
            fixtures.Harm(machine, Vector3.UnitX, 0.5f);
            Assert.NotEqual(stood.Rotation, machine.Get<TransformComponent>().Rotation);
            Use("Wrench", 3f);
            Assert.Equal(0.5f, Left(), 0.001f);
            Use("WeldingTorch");
            Use("WeldingTorch");
            Assert.Equal(0.8f, Left(), 0.001f);
            Use("WeldingTorch", 3f);
            Assert.Equal(0.8f, Left(), 0.001f);
            Use("MetalSheet");
            Assert.Equal(1f, Left(), 0.001f);
            Assert.True(MathF.Abs(Quaternion.Dot(stood.Rotation, machine.Get<TransformComponent>().Rotation)) > 0.99999f, "it still leans");

            // As if it had come off and lain down a bit further on.
            fixtures.Harm(machine, Vector3.UnitX, 1f);
            Assert.True(CarFixtureSystem.Loose(machine));
            ref var lies = ref machine.Get<TransformComponent>();
            lies.Position += new Vector3D<double>(0.3, 0.4, 0);
            lies.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
            Use("WeldingTorch", 3f);
            Assert.True(CarFixtureSystem.Loose(machine));
            Use("Wrench");
            Assert.Equal(0.25f, Left(), 0.001f);
            var now = machine.Get<TransformComponent>();
            Assert.True((now.Position - stood.Position).Length < 0.01 && MathF.Abs(Quaternion.Dot(stood.Rotation, now.Rotation)) > 0.9999f, $"it is at {now.Position}, not {stood.Position}");
            Assert.True(online.Until(() => online.Seen<BoltedComponent>(online.IdOf(machine))?.Integrity is > 0.2f), "nobody was told");

            // With nowhere to go back to it is set upright where it lies.
            fixtures.Harm(machine, Vector3.UnitX, 1f);
            machine.Remove<MountedComponent>();
            ref var far = ref machine.Get<TransformComponent>();
            far.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
            far.Position = stood.Position - Vector3.Transform(center, far.Rotation).ToDouble() + new Vector3D<double>(0, size.X / 2f, 0);
            Use("Wrench");
            now = machine.Get<TransformComponent>();
            Assert.Equal(0.25f, Left(), 0.001f);
            Assert.True(Vector3.Transform(Vector3.UnitY, now.Rotation).Y > 0.999f && Math.Abs(now.Position.Y + center.Y - size.Y / 2f - stood.Position.Y) < 0.02, $"it stands at {now.Position}, not {stood.Position}");
        }
        finally
        {
            online.EmptyHands();
            // What was shaken off its board lies about too.
            online.Core.World.Query(new QueryDescription().WithAll<BoardPartItemComponent>(), (Entity e) => made.Add(e));
            foreach (var e in made) if (e.IsAlive()) online.Core.World.Destroy(e);
        }
    }

    /// <summary>A wrench unbolts a machine, whoever takes hold of it slides it along upright, and it is bolted down where it stands then.</summary>
    [Fact]
    public void WhatIsUnboltedIsSlidAround()
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        var machine = online.Spawn("VendingMachine", new Vector3(0f, 0f, -1.4f));
        try
        {
            online.Run(3);
            var stood = machine.Get<TransformComponent>();
            var (center, size) = CarFixtureSystem.BoxOf(machine);
            var feet = online.Player.Get<TransformComponent>().Position;
            // Its front, at the height of a hand.
            Vector3 grab = new(center.X, 1f, center.Z + size.Z / 2f);
            Vector3 held = (stood.Position - feet).ToFloat() + Vector3.Transform(grab, stood.Rotation);
            void Wrench(Func<bool> done)
            {
                var wrench = online.Hold("Wrench");
                for (int i = 0; i < 200 && !done(); i++)
                {
                    var t = machine.Get<TransformComponent>();
                    online.Send(new BuildWorkMessage { Held = online.IdOf(wrench), Item = online.IdOf(machine), Point = t.Position + Vector3.Transform(center, t.Rotation).ToDouble(), Seconds = 0.1f });
                    online.Run(3);
                }
                online.EmptyHands();
            }
            void Slide(Vector3 by, int ticks)
            {
                for (int i = 0; i < ticks; i++)
                {
                    online.Send(new DragMessage { Thing = online.IdOf(machine), Grab = grab, To = held + by });
                    online.Run(1);
                }
            }
            string Told() => $"{machine.Get<TransformComponent>().Position} from {stood.Position}, turned {machine.Get<TransformComponent>().Rotation}";
            Slide(new Vector3(1f, 0f, 0f), 30);
            Assert.Equal(stood.Position, machine.Get<TransformComponent>().Position);

            Wrench(() => CarFixtureSystem.Loose(machine));
            Assert.True(CarFixtureSystem.Loose(machine), "it is still bolted down");
            Assert.True(online.Until(() => online.Seen<BoltedComponent>(online.IdOf(machine))?.Unbolted == true), "nobody was told");
            Assert.True(online.Until(() => !machine.Has<TumblingComponent>()), "it doesn't stand still: " + Told());
            Assert.True((machine.Get<TransformComponent>().Position - stood.Position).Length < 0.1, Told());

            Slide(new Vector3(1f, 0f, 0f), 120);
            var now = machine.Get<TransformComponent>();
            Assert.True(now.Position.X - stood.Position.X is > 0.5 and < 1.6, Told());
            Assert.True(Vector3.Transform(Vector3.UnitY, now.Rotation).Y > 0.99f && Math.Abs(now.Position.Y - stood.Position.Y) < 0.1, Told());
            // Pulled right at them it stops short.
            Slide(new Vector3(-1f, 0f, 2f), 120);
            now = machine.Get<TransformComponent>();
            Assert.True((now.Position - online.Player.Get<TransformComponent>().Position).Length > size.Z / 2f, Told());
            online.Send(new DragMessage());
            Assert.True(online.Until(() => !machine.Has<DraggedComponent>() && !machine.Has<TumblingComponent>()), "it doesn't stand still: " + Told());

            now = machine.Get<TransformComponent>();
            Wrench(() => !CarFixtureSystem.Loose(machine));
            Assert.False(CarFixtureSystem.Loose(machine), "it is still loose");
            Assert.Equal(1f, machine.Get<BoltedComponent>().Integrity);
            Assert.True((machine.Get<TransformComponent>().Position - now.Position).Length < 0.1, Told());
        }
        finally
        {
            online.EmptyHands();
            online.Core.World.Destroy(machine);
            online.Core.World.Destroy(pull);
        }
    }

    /// <summary>What only stands on a car stays there while that stands, and falls off when it tips over.</summary>
    [Fact]
    public void WhatIsUnboltedFallsOffACarThatTipsOver()
    {
        var pull = online.Core.World.Create(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(120f, 30f, 60f), Strength = 1f });
        var made = new List<Entity> { pull };
        var stood = online.Player.Get<TransformComponent>();
        try
        {
            var buggy = online.Spawn("Buggy", new Vector3(14f, 0.1f, -1.5f));
            buggy.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2f); // clear of the wall
            made.Add(buggy);
            var (chair, console) = (Entity.Null, Entity.Null);
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && (chair = On<ChairComponent>(buggy)) != Entity.Null && (console = On<BoardComponent>(buggy)) != Entity.Null), "no seat or console");
            made.AddRange([chair, console, .. online.System<CarTankSystem>().Of(buggy)]);
            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(0f, 0f, 0.5f), buggy.Get<TransformComponent>().Rotation).ToDouble();
            online.Run(1);
            online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
            var car = Entity.Null;
            Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
            made.Add(car);
            console.Get<BoltedComponent>().Unbolted = true;
            online.Run(90);
            var spaces = online.System<SpaceSystem>();
            Assert.Equal(car.Get<SpaceComponent>().Slot, spaces.SlotOf(console));
            var motion = car.Get<ShipComponent>().Motion;
            online.System<ShipSystem>().Keep(car, motion with { Position = motion.Position + new Vector3D<double>(0, 1.5, 0), Rotation = motion.Rotation * Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitZ, Math.PI / 2), Velocity = default, Turning = default });
            Assert.True(online.Until(() => spaces.SlotOf(console) == 0), "it is still on it");
            Assert.True(online.Until(() => !console.Has<TumblingComponent>(), 25), "it still tumbles");
        }
        finally
        {
            online.Send(new ChairUseMessage { Chair = 0 });
            online.Until(() => !online.Player.Has<SeatedComponent>());
            foreach (var e in made) if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Set(stood);
            online.Run(3);
        }
    }

    /// <summary>A harmed block gets its integrity back the same way.</summary>
    [Fact]
    public void ToolsMendBlocks()
    {
        var buggy = online.Spawn("Buggy", new Vector3(0f, 0.1f, -2.2f));
        try
        {
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && On<ChairComponent>(buggy) != Entity.Null && On<BoardComponent>(buggy) != Entity.Null), "no seat or console");
            var (blocks, building) = (buggy.Get<BlockGridComponent>().Grid, online.System<BuildingSystem>());
            var t = buggy.Get<TransformComponent>();
            var from = BuildingSystem.Shoulders(online.Player, building.Rules);
            var cell = CarLayout.Blocks(blocks).Select(b => b.Cell).MinBy(c => (BlockGridSystem.ToWorld(t, c.Center) - from).Length);
            var sheet = online.Hold("MetalSheet");
            var place = new BuildPlace(buggy, cell, BlockSide.Up, Entity.Null, BlockGridSystem.ToWorld(t, cell.Center), Edge: BlockSide.North);
            Assert.NotEqual("MendPatch", building.MoveAt(sheet, place, 0)?.Id);
            online.System<BlockGridSystem>().Damage(buggy, cell, 0.6f, 0.05f);
            Assert.Equal(0.6, blocks.IntegrityAt(cell), 0.001);
            var torch = online.Hold("WeldingTorch");
            Assert.Equal("MendWeld", building.MoveAt(torch, place, 0)?.Id);
            for (int i = 0; i < 100 && blocks.IntegrityAt(cell) < 0.7; i++) building.Work(online.Player, torch, place, 0, 0.1f);
            Assert.Equal(0.8, blocks.IntegrityAt(cell), 0.001);
        }
        finally
        {
            online.EmptyHands();
            foreach (var e in new[] { On<ChairComponent>(buggy), On<BoardComponent>(buggy), buggy }.Concat(online.System<CarTankSystem>().Of(buggy)))
                if (e != Entity.Null && e.IsAlive()) online.Core.World.Destroy(e);
        }
    }

    /// <summary>A ship that comes down hard pulls at the bolts of its machines, and one that comes down softly doesn't.</summary>
    [Fact]
    public void ACrashPullsAtWhatIsBoltedToAShip()
    {
        var (ships, spaces) = (online.System<ShipSystem>(), online.System<SpaceSystem>());
        int slot = spaces.Open("Shuttle", mapInit: true, out string error);
        Assert.True(slot > 0, error);
        try
        {
            var machine = Entity.Null;
            online.Core.World.Query(new QueryDescription().WithAll<MachineComponent, TransformComponent>().WithNone<ParentComponent>(), (Entity e) => { if (spaces.SlotOf(e) == slot) machine = e; });
            Assert.NotEqual(Entity.Null, machine);
            online.Run(2);
            float Left() => machine.Has<BoltedComponent>() ? machine.Get<BoltedComponent>().Integrity : 1f;
            var hull = ships.HullOf(slot)!.Value;
            var over = new Vector3D<double>(online.Player.Get<TransformComponent>().Position.X, hull.Half.Y - hull.Center.Y + 4.0, 0);
            string Down(double speed)
            {
                ships.Set(slot, new ShipMotion(over, Quaternion<double>.Identity, new(0, -speed, 0), default, default));
                online.Run(speed > 10 ? 40 : 120);
                return $"{ships.MotionOf(slot)}, integrity {Left()}";
            }
            string told = Down(2.0);
            Assert.True(Left() == 1f, told);
            told = Down(40.0);
            Assert.True(Left() is > 0.1f and < 0.9f, told);
        }
        finally { spaces.Close(slot); }
    }

    /// <summary>On the side of a planet it stands on the ground there, and so does what is on it.</summary>
    [Fact]
    public void ItStandsUprightWhereverItIsPut()
    {
        var tilt = Quaternion.CreateFromYawPitchRoll(0.4f, 0f, 1f);
        var pull = online.Core.World.Create(new TransformComponent { Position = new(0, 300, 0), Rotation = tilt, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(60f), Strength = 1f });
        try
        {
            online.Run(2);
            var at = online.Player.Get<TransformComponent>().Position;
            var buggy = online.Spawn("Buggy", new Vector3((float)-at.X, 300f - (float)at.Y, (float)-at.Z));
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>()));
            foreach (var e in new[] { buggy, On<ChairComponent>(buggy), On<BoardComponent>(buggy) })
            {
                Assert.NotEqual(Entity.Null, e);
                Vector3 up = Vector3.Transform(Vector3.UnitY, e.Get<TransformComponent>().Rotation);
                Assert.True(Vector3.Distance(up, Vector3.Transform(Vector3.UnitY, tilt)) < 0.01f, $"{up}");
            }
        }
        finally { online.Core.World.Destroy(pull); }
    }

    /// <summary>Someone aboard a ship puts one down: outside it stands in the space around the ship, where whoever steps off can touch it, and in the hold it stays aboard.</summary>
    [Theory]
    [InlineData("Buggy", 8f, true)]
    [InlineData("Buggy", 2f, true)] // half in the ship's box
    [InlineData("MechWalker", 8f, true)]
    [InlineData("Buggy", -0.5f, false)]
    public void PutDownFromAboardAShipItCanBeTouchedOutside(string vehicle, float aside, bool outside)
    {
        var (spaces, ships) = (online.System<SpaceSystem>(), online.System<ShipSystem>());
        int ship = spaces.Open("Shuttle", mapInit: true, out string error);
        Assert.True(ship > 0, error);
        Entity made = Entity.Null;
        try
        {
            ships.Set(ship, new ShipMotion(new(0, 200, 0), Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitY, 0.6), default, default, default));
            var at = spaces.Map.Middle(ship) + new Vector3D<double>(aside, 0.02, -2);
            Assert.True(ships.Between(ship, 0, out var pose));
            made = online.Spawn(vehicle, (at - online.Player.Get<TransformComponent>().Position).ToFloat());
            Assert.True(online.Until(() => !made.Has<AssemblyComponent>()));
            var stands = made.Get<TransformComponent>();
            Assert.Equal(outside ? 0 : ship, spaces.SlotOf(made));
            Assert.InRange((stands.Position - (outside ? pose.Of(at) : at)).Length, 0, 0.3);
            Assert.Contains(Near(made), e => e.Has<ChairComponent>() && spaces.SlotOf(e) == spaces.SlotOf(made));
            if (!outside) return;
            // It is there for someone who stands outside.
            var layout = CarLayout.Of(made.Get<BlockGridComponent>().Grid, online.Core.Blocks, BlockSide.North);
            var from = BlockGridSystem.ToWorld(stands, layout.Center with { Y = layout.Max.Y + 3f });
            Assert.True(online.Core.WorldQuery.RaycastWorld(from, Vector3.Transform(-Vector3.UnitY, stands.Rotation), 3f + layout.Max.Y - layout.Min.Y, out _), "a line from outside goes through it");
        }
        finally
        {
            if (made != Entity.Null) foreach (var e in Near(made)) online.Core.World.Destroy(e);
            spaces.Close(ship);
            online.Run(2);
        }
    }

    /// <summary>Driven off a ship that moves and turns, a car goes on as fast in the space around that, and can be touched where it is parked. Driven in again, it is aboard.</summary>
    [Fact]
    public void DrivenOffAShipItIsInTheSpaceAround()
    {
        var (spaces, ships, cars) = (online.System<SpaceSystem>(), online.System<ShipSystem>(), online.System<CarSpaceSystem>());
        int ship = spaces.Open("Shuttle", mapInit: true, out string error);
        Assert.True(ship > 0, error);
        Entity made = Entity.Null, car = Entity.Null;
        try
        {
            ships.Set(ship, new ShipMotion(new(0, 200, 0), Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitY, 0.6), new(2, 0, 0), new Vector3(0, 0.1f, 0), default));
            made = online.Spawn("Buggy", (spaces.Map.Middle(ship) + new Vector3D<double>(-0.5, 0.02, -2) - online.Player.Get<TransformComponent>().Position).ToFloat());
            Assert.True(online.Until(() => !made.Has<AssemblyComponent>()));
            car = cars.Start(made, Near(made).First(e => e.Has<ChairComponent>()));
            online.Run(2);
            Assert.Equal(ship, car.Get<ShipComponent>().Around);

            // Out at the back, at 3 m/s.
            int own = car.Get<SpaceComponent>().Slot;
            Vector3D<double> Real(int slot) => ships.Between(own, slot, out var way) ? way.Of(spaces.Map.Middle(own)) : default;
            ships.Keep(car, car.Get<ShipComponent>().Motion with { Position = new(0, 0.6, 9), Velocity = new(0, 0, 3) });
            ships.Look();
            var (was, expected) = (Real(0), ships.VelocityAt(ship, spaces.Map.Middle(ship) + new Vector3D<double>(0, 0.6, 9)) + Vector3.Transform(new Vector3(0, 0, 3), ships.MotionOf(ship)!.Value.Rotation.ToFloat()));
            online.Run(1);
            Assert.Equal(0, car.Get<ShipComponent>().Around);
            Assert.InRange((Real(0) - was).Length, 0, 0.3);
            Assert.InRange((car.Get<ShipComponent>().Motion.Velocity.ToFloat() - expected).Length(), 0f, 0.5f);

            // Back in.
            Assert.True(ships.Between(ship, 0, out var pose));
            ships.Set(own, new ShipMotion(pose.Of(spaces.Map.Middle(ship) + new Vector3D<double>(0, 0.8, 0)), pose.Turn, ships.MotionOf(ship)!.Value.Velocity, default, default));
            online.Run(1);
            Assert.Equal(ship, car.Get<ShipComponent>().Around);
            Assert.InRange(car.Get<ShipComponent>().Motion.Velocity.Length, 0, 0.5);

            // Out for good, and parked.
            ships.Keep(car, car.Get<ShipComponent>().Motion with { Position = new(0, 0.6, 9) });
            online.Run(1);
            cars.Park(car);
            Assert.Equal(0, spaces.SlotOf(made));
            var stands = made.Get<TransformComponent>();
            var layout = CarLayout.Of(made.Get<BlockGridComponent>().Grid, online.Core.Blocks, BlockSide.North);
            Assert.True(online.Core.WorldQuery.RaycastWorld(BlockGridSystem.ToWorld(stands, layout.Center with { Y = layout.Max.Y + 3f }), Vector3.Transform(-Vector3.UnitY, stands.Rotation), 3f + layout.Max.Y - layout.Min.Y, out _), "a line from outside goes through it");
        }
        finally
        {
            if (car.IsAlive()) cars.Park(car);
            if (made != Entity.Null) foreach (var e in Near(made)) online.Core.World.Destroy(e);
            spaces.Close(ship);
            online.Run(2);
        }
    }

    /// <summary>A vehicle and what came with it.</summary>
    private List<Entity> Near(Entity made)
    {
        var (at, found) = (made.Get<TransformComponent>().Position, new List<Entity> { made });
        online.Core.World.Query(new QueryDescription().WithAll<TransformComponent>().WithAny<ChairComponent, BoardComponent, CarTankComponent>(), (Entity e, ref TransformComponent t) => { if ((t.Position - at).Length < 5.0) found.Add(e); });
        return found;
    }

    /// <summary>Someone and something in its way: both are knocked away, and it loses some speed.</summary>
    private void RunInto(Entity car)
    {
        var ship = car.Get<ShipComponent>().Motion;
        // Back the way it came: that is clear.
        var ahead = -Vector3D.Normalize(new Vector3D<double>(ship.Velocity.X, 0, ship.Velocity.Z));
        var ships = online.System<ShipSystem>();
        int slot = car.Get<SpaceComponent>().Slot;
        float half = ships.HullOf(slot)!.Value.Half.Length();
        var way = ahead.ToFloat();
        Vector3D<double> spot = ship.Position + ahead * (half + 1.5), own = online.Player.Get<TransformComponent>().Position;
        double floor = _floor;
        var person = online.System<MapSystem>().SpawnCharacter("ArmoredFoe", new Vector3D<double>(spot.X, floor, spot.Z), 0f, false);
        var item = online.Spawn("Broom", (new Vector3D<double>(spot.X, floor, spot.Z) + ahead * 1.5 - own).ToFloat());
        try
        {
            online.Run(2);
            var lay = item.Get<ItemPlacementComponent>();
            Assert.Equal(PlacementKind.Floor, lay.Kind);
            ships.Keep(car, car.Get<ShipComponent>().Motion with { Velocity = ahead * 9.0 });
            var stood = person.Get<TransformComponent>().Position;
            float fastest = 0f, slowest = 9f;
            var spaces = online.System<SpaceSystem>();
            for (int i = 0; i < 60 && item.Get<ItemPlacementComponent>().Revision == lay.Revision; i++)
            {
                online.Run(1);
                // In the car's own space there is no ground.
                Assert.NotEqual(slot, spaces.SlotOf(person));
                fastest = MathF.Max(fastest, Vector3.Dot(person.Get<CombatMovementComponent>().Velocity, way));
                slowest = MathF.Min(slowest, (float)car.Get<ShipComponent>().Motion.Velocity.Length);
            }
            string told = $"person {stood} -> {person.Get<TransformComponent>().Position} at {fastest}, {Told(car)}, item {lay.Rest} -> {item.Get<ItemPlacementComponent>().Rest}";
            Assert.True(fastest > 5f, told);
            Assert.True(slowest < 8.8f && slowest > 3f, told);
            var now = item.Get<ItemPlacementComponent>();
            Assert.True(now.Revision > lay.Revision && Vector3D.Dot(now.Rest - lay.Rest, ahead) > 0.5 && now.Rise > 0f, told);
            Assert.True(Math.Abs(now.Rest.Y - lay.Rest.Y) < 0.3, told);
            // The clients see it fly.
            Assert.True(online.Until(() => online.Seen<ItemPlacementComponent>(online.IdOf(item))?.Rise == now.Rise), told);
        }
        finally { online.Core.World.Destroy(person); }
    }

    private double _floor;

    private void Drive(Entity buggy)
    {
        buggy.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2f);
        Vector3 From(Entity e, float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), e.Get<TransformComponent>().Rotation);
        Assert.True(online.Until(() => online.System<CarTankSystem>().Of(buggy).Count == 1), "no tank");
        var tank = online.System<CarTankSystem>().Of(buggy)[0];
        Assert.True(online.Until(() => online.Seen<CarTankComponent>(online.IdOf(tank)) != null), "the tank wasn't told");
        var (chair, console) = (Entity.Null, Entity.Null);
        Assert.True(online.Until(() => (chair = On<ChairComponent>(buggy)) != Entity.Null && (console = On<BoardComponent>(buggy)) != Entity.Null), "no seat or console");

        _floor = online.Player.Get<TransformComponent>().Position.Y;

        // It comes with some, and the jerry can goes on top.
        double comes = tank.Get<FluidVesselComponent>().Litres!.GetValueOrDefault("Gasoline");
        Assert.True(comes > 20.0, $"{comes}");
        online.Player.Get<TransformComponent>().Position = tank.Get<TransformComponent>().Position + From(tank, 0f, -0.4f, -1f).ToDouble();
        var can = online.Hold("JerryCan");
        online.Run(3);
        online.Send(new VesselExchangeMessage { Tool = online.IdOf(can), Target = online.IdOf(tank) });
        Assert.True(online.Until(() => tank.Get<FluidVesselComponent>().Total > comes + 9.9), "nothing was poured");
        online.EmptyHands();

        online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + From(buggy, 0f, 0f, 0.5f).ToDouble();
        online.Send(new ChairUseMessage { Chair = online.IdOf(chair) });
        Assert.True(online.Until(() => online.Player.Has<SeatedComponent>()), "didn't sit");
        var car = Entity.Null;
        Assert.True(online.Until(() => (car = Only<CarComponent>()) != Entity.Null), "it is no car");
        Assert.Equal(buggy, car.Get<CarComponent>().Grid);
        Assert.True(online.Until(() => online.Seen<CarComponent>(online.IdOf(car)) != null), "the car wasn't told");

        // The green switch stays down.
        online.Run(5);
        At(console);
        Assert.True(online.Until(() => online.Player.Has<MachineOperatorComponent>()), "didn't get to the console");
        for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
        At(console);
        Assert.True(online.Until(() => car.Get<CarComponent>().Revs > 500f), "the engine didn't start");

        var from = car.Get<ShipComponent>().Motion.Position;
        float most = 0f;
        for (int i = 0; i < 75; i++)
        {
            At(console, "steer", 30f, "gas");
            online.Run(1);
            most = MathF.Max(most, car.Get<CarComponent>().Speed);
        }
        Assert.Equal(Index(console, "gas"), online.Player.Get<MachineOperatorComponent>().Foot.Get<MachineControlComponent>().Index);
        Assert.True(most > 2f, Told(car));
        Assert.True(car.Get<CarComponent>().Steer > 3f, Told(car));
        Assert.True((car.Get<ShipComponent>().Motion.Position - from).Length > 1.0);
        Assert.True(tank.Get<FluidVesselComponent>().Total < comes + 10.0, "it burnt nothing");
        Assert.True(online.Seen<CarComponent>(online.IdOf(car))!.Value.Speed > 1f, Told(car));

        RunInto(car);

        for (int i = 0; i < 240 && MathF.Abs(car.Get<CarComponent>().Speed) > 0.05f; i++) { At(console, null, 0f, "brake"); online.Run(1); }
        Assert.True(MathF.Abs(car.Get<CarComponent>().Speed) < 0.1f, Told(car));

        // Off again, and out: it stays where it is, as blocks.
        for (int i = 0; i < 30; i++) { At(console, "start", 0.012f); online.Run(1); }
        At(console);
        Assert.True(online.Until(() => car.Get<CarComponent>().Revs == 0f), "the engine didn't stop");
        online.Send(new MachineInputMessage { Sequence = ++_sequence, Grab = -1, Hover = -1, Held = -1, Foot = -1 });
        online.Send(new ChairUseMessage { Chair = 0 });
        Assert.True(online.Until(() => !online.Player.Has<SeatedComponent>()), "didn't get out");
        Assert.True(online.Until(() => !car.IsAlive() && buggy.IsAlive()), "it wasn't parked");
        Assert.Equal(0, online.System<SpaceSystem>().SlotOf(buggy));
        Assert.True(tank.IsAlive() && tank.Get<FluidVesselComponent>().Total > comes + 9.0, "parking lost the fuel");
    }
}

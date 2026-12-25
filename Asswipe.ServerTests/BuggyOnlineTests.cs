using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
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
        // Always from the same place, wherever the tests before left the player: something it can't climb stands a little to the east.
        var player = online.Player.Get<TransformComponent>().Position.ToFloat();
        try { Drive(online.Spawn("Buggy", new Vector3(-6f - player.X, 0.1f, -1.5f - player.Z))); }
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

    private void Drive(Entity buggy)
    {
        buggy.Get<TransformComponent>().Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2f);
        Vector3 From(Entity e, float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), e.Get<TransformComponent>().Rotation);
        Assert.True(online.Until(() => online.System<CarTankSystem>().Of(buggy).Count == 1), "no tank");
        var tank = online.System<CarTankSystem>().Of(buggy)[0];
        Assert.True(online.Until(() => online.Seen<CarTankComponent>(online.IdOf(tank)) != null), "the tank wasn't told");
        var (chair, console) = (Entity.Null, Entity.Null);
        Assert.True(online.Until(() => (chair = On<ChairComponent>(buggy)) != Entity.Null && (console = On<BoardComponent>(buggy)) != Entity.Null), "no seat or console");

        // The jerry can goes into the tank.
        online.Player.Get<TransformComponent>().Position = tank.Get<TransformComponent>().Position + From(tank, 0f, -0.4f, -1f).ToDouble();
        var can = online.Hold("JerryCan");
        online.Run(3);
        online.Send(new VesselExchangeMessage { Tool = online.IdOf(can), Target = online.IdOf(tank) });
        Assert.True(online.Until(() => tank.Get<FluidVesselComponent>().Total > 9.9), "nothing was poured");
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
        // It may still be rolling back a little from being put down.
        for (int i = 0; i < 110; i++)
        {
            At(console, "steer", 30f, "gas");
            online.Run(1);
            most = MathF.Max(most, car.Get<CarComponent>().Speed);
        }
        Assert.Equal(Index(console, "gas"), online.Player.Get<MachineOperatorComponent>().Foot.Get<MachineControlComponent>().Index);
        Assert.True(most > 2f, Told(car));
        Assert.True(car.Get<CarComponent>().Steer > 3f, Told(car));
        Assert.True((car.Get<ShipComponent>().Motion.Position - from).Length > 1.0);
        Assert.True(tank.Get<FluidVesselComponent>().Total < 10.0, "it burnt nothing");
        Assert.True(online.Seen<CarComponent>(online.IdOf(car))!.Value.Speed > 1f, Told(car));

        for (int i = 0; i < 240 && car.Get<CarComponent>().Speed > 0.05f; i++) { At(console, null, 0f, "brake"); online.Run(1); }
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
        Assert.True(tank.IsAlive() && tank.Get<FluidVesselComponent>().Total > 9.0, "parking lost the fuel");
    }
}

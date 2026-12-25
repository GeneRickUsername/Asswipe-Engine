using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Cars;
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
    private Entity On<T>(Entity buggy)
    {
        var (found, middle) = (Entity.Null, buggy.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(1.5f, 1f, 2f), buggy.Get<TransformComponent>().Rotation).ToDouble());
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
            Assert.True(online.Until(() => !car.IsAlive(), 30), "it wasn't parked");
        }
        finally { online.Core.World.Destroy(pull); }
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
            for (int i = 0; i < 60 && item.Get<ItemPlacementComponent>().Revision == lay.Revision; i++)
            {
                online.Run(1);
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

using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Building;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>Wiring panels on a server: a player puts one in a socket of a machine's model, and takes it out again.</summary>
[Collection(OnlineCollection.Name)]
public sealed class PanelSocketOnlineTests(OnlineServer online) : IDisposable
{
    private readonly Vector3D<double> _from = online.Player.Get<TransformComponent>().Position;
    private Entity _machine = Entity.Null;

    /// <summary>Leaves the place as it was for the next test.</summary>
    public void Dispose()
    {
        online.EmptyHands();
        if (_machine != Entity.Null) online.System<BuildingSystem>().DespawnEntity(_machine);
        online.Player.Get<TransformComponent>().Position = _from;
        online.Run(3);
    }

    private BoardBayComponent? Bay(Entity machine) => online.Seen<BoardBayComponent>(online.IdOf(machine));

    private Entity Machine(string prototype, int sockets)
    {
        var machine = _machine = online.Spawn(prototype, new Vector3(0f, 0f, -1.2f));
        Assert.True(online.Until(() => online.Seen<PanelSocketsComponent>(online.IdOf(machine)) is { } seen && seen.Sockets.Count == sockets), "wasn't told of its sockets");
        online.Run(3); // its controls come
        return machine;
    }

    private static Vector3D<double> Middle(Entity machine, string socket) =>
        PanelSockets.FrameOf(machine.Get<TransformComponent>(), PanelSockets.Of(machine).First(s => s.Name == socket)).Center;

    /// <summary>In front of a socket, where the player can reach it, looking at it.</summary>
    private BuildPlace? Look(Entity machine, string socket, Entity held)
    {
        var frame = PanelSockets.FrameOf(machine.Get<TransformComponent>(), PanelSockets.Of(machine).First(s => s.Name == socket));
        var at = frame.World(Vector2.Zero, 1f);
        online.Player.Get<TransformComponent>().Position = at with { Y = machine.Get<TransformComponent>().Position.Y };
        return online.System<BuildingSystem>().Find(online.Player, held, at + Vector3D<double>.UnitY * 0.5, Vector3.Normalize(-frame.Normal - Vector3.UnitY * 0.5f), 5f, 0);
    }

    /// <summary>Works at a point over the network until it is so. Work can go wrong and use up the material: then with new material.</summary>
    private bool Work(Entity machine, string socket, string tool, Func<bool> so)
    {
        for (int i = 0; i < 400 && !so(); i++)
        {
            if (online.Held == Entity.Null) { online.Hold(tool); online.Run(2); }
            Look(machine, socket, online.Held);
            online.Send(new BuildWorkMessage { Held = online.IdOf(online.Held), Item = online.IdOf(machine), Side = (byte)CardinalSide.Down, Point = Middle(machine, socket), Seconds = 0.5f });
            online.Run(15);
        }
        return so();
    }

    [Fact]
    public void AMachineWithoutAPanelTakesOneInAFreeSocket()
    {
        var console = Machine("CarConsole", 4);
        Assert.False(console.Has<BoardBayComponent>());
        var mount = online.Hold("BoardMount");
        online.Run(2);
        // The pedals are in the way at the front.
        Assert.Null(Look(console, "", mount));
        Assert.Equal(console, Look(console, "left", mount)?.Item);

        Assert.True(Work(console, "left", "BoardMount", () => Bay(console) != null), "no panel");
        var bay = Bay(console)!.Value;
        Assert.Equal("left", bay.Socket);
        Assert.True(Vector3.Distance(bay.Normal, -Vector3.UnitX) < 1e-3f, $"{bay.Normal}");
        // The board it had is in it, and still runs the console.
        Assert.True(BoardBays.Connected(console.Get<BoardBayComponent>()));
        online.EmptyHands();
        Assert.Null(Look(console, "back", online.Hold("BoardMount"))); // it has one now
    }

    [Fact]
    public void APanelThatCameWithTheMachineIsInItsFirstSocketAndCanBeMoved()
    {
        var printer = Machine("ChipPrinter", 2);
        var socket = PanelSockets.Of(printer)[0];
        Assert.Equal((socket.Center, ""), (printer.Get<BoardBayComponent>().Center, printer.Get<BoardBayComponent>().Socket));
        Assert.True(Vector3.Distance(new Vector3(0f, 0.33f, 0.501f), socket.Center) < 1e-4f, $"{socket.Center}");

        ref var bay = ref printer.Get<BoardBayComponent>();
        (bay.CoverOff, bay.BoardOut) = (true, true);
        online.Hold("Screwdriver");
        Assert.True(Work(printer, "", "Screwdriver", () => !printer.Has<BoardBayComponent>()), "it didn't come out");
        online.EmptyHands();
        Assert.True(Work(printer, "back", "BoardMount", () => printer.Has<BoardBayComponent>()), "it didn't go in at the back");
        Assert.Equal("back", printer.Get<BoardBayComponent>().Socket);
    }

    [Fact]
    public void SocketsThatAreWrittenDownCountInsteadOfTheModels()
    {
        var printer = _machine = online.Spawn("ChipPrinter", new Vector3(0f, 0f, -1.2f));
        var socket = new PanelSocket { Name = "top", Center = new Vector3(0f, 1.01f, 0f), Normal = Vector3.UnitY, Up = -Vector3.UnitZ };
        printer.Add(new PanelSocketsComponent { Sockets = [socket] });
        Assert.True(online.Until(() => Bay(printer) is { Socket: "top" }), "its panel wasn't put there");
        Assert.Equal((socket.Center, socket.Normal, socket.Up), (Bay(printer)!.Value.Center, Bay(printer)!.Value.Normal, Bay(printer)!.Value.Up));
        Assert.Equal(socket, Assert.Single(PanelSockets.Of(printer)));
    }

    /// <summary>The console's model has no sockets: its panel's own place counts as one, in a recess of its solid box.</summary>
    [Fact]
    public void AMachineWhoseModelHasNoSocketsKeepsThePlaceItHad()
    {
        var console = Machine("MachineConsole", 1);
        Assert.Equal(new Vector3(0f, 0.33f, 0.402f), console.Get<BoardBayComponent>().Center);
        ref var bay = ref console.Get<BoardBayComponent>();
        (bay.CoverOff, bay.BoardOut) = (true, true);
        Assert.Equal(console, Look(console, "", online.Hold("Screwdriver"))?.Item);
    }
}

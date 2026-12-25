using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Machines;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>Hooking up a machine on a server: what a player asks for over the network happens there, and comes back to everyone.</summary>
[Collection(OnlineCollection.Name)]
public sealed class BoardWorkOnlineTests(OnlineServer online)
{
    private void Ask(Entity machine, BoardDeed deed) =>
        online.Send(new BoardWorkMessage { Machine = online.IdOf(machine), Held = online.Held == Entity.Null ? 0 : online.IdOf(online.Held), Deed = deed });

    private BoardComponent? Board(Entity machine) => online.Seen<BoardComponent>(online.IdOf(machine));
    private BoardBayComponent? Bay(Entity machine) => online.Seen<BoardBayComponent>(online.IdOf(machine));

    private Entity Machine()
    {
        var machine = online.Spawn("VendingMachine", new Vector3(0f, 0f, -0.9f));
        Assert.True(online.Until(() => Board(machine) != null));
        online.Run(3); // its buttons and lamps bring their hooks
        return machine;
    }

    private Entity OpenMachine()
    {
        var machine = Machine();
        online.Hold("Screwdriver");
        for (int i = 0; i < BoardBays.Screws.Length; i++) Ask(machine, new BoardDeed(BoardAct.ScrewOut, X: i));
        Assert.True(online.Until(() => Bay(machine) is { CoverOff: true }));
        return machine;
    }

    [Fact]
    public void APlayerSeesTheBoardAndWhatToolsDo()
    {
        var machine = Machine();
        Assert.Equal(machine.Get<BoardComponent>().Parts.Select(p => p.Id), Board(machine)!.Value.Parts.Select(p => p.Id));
        uint tool = online.IdOf(online.Hold("Screwdriver"));
        Assert.True(online.Until(() => online.Seen<ToolComponent>(tool) is { Ratings.Count: > 0 }));
    }

    [Fact]
    public void WiresAreLaidSolderedAndCut()
    {
        var machine = OpenMachine();
        var work = online.System<BoardWorkSystem>();
        online.Hold("WireSpool");
        var layout = work.LayoutOf(machine);
        // A hook and a part's pin with nothing between them yet.
        var hooks = layout.Pins.Where(p => p.Kind == BoardPinKind.Source).Select(p => BoardEditing.Point(p));
        var (hook, pin) = hooks.SelectMany(a => layout.Pins.Where(p => BoardEditing.NeedsSolder(p)).Select(p => (A: a, B: BoardEditing.Point(p))))
            .First(ends => work.Problem(online.Held, machine, new BoardDeed(BoardAct.Join, ends.A, ends.B)) == null);
        BoardWire? Wire() => Board(machine)?.Wires?.FirstOrDefault(w => w.A == hook && w.B == pin);

        Ask(machine, new BoardDeed(BoardAct.Join, hook, pin));
        Assert.True(online.Until(() => Wire() is { LooseA: false, LooseB: true }));
        online.Hold("SolderingIron");
        Ask(machine, new BoardDeed(BoardAct.Solder, pin));
        Assert.True(online.Until(() => Wire() is { } wire && BoardEditing.Carries(wire)));
        var nets = BoardEditing.Nets(machine.Get<BoardComponent>().Wires!);
        Assert.Equal(nets(hook), nets(pin));
        online.Hold("WireCutters");
        Ask(machine, new BoardDeed(BoardAct.CutWire, hook, pin));
        Assert.True(online.Until(() => Board(machine)!.Value.Wires != null && Wire() == null));
    }

    [Fact]
    public void APartComesOffIntoTheHandAndGoesBack()
    {
        var machine = OpenMachine();
        var part = machine.Get<BoardComponent>().Parts.First(p => p.Kind != BoardPartKind.Chip);
        var (x, y) = online.System<BoardWorkSystem>().LayoutOf(machine).Parts.Where(p => p.Id == part.Id).Select(p => (p.X, p.Y)).Single();
        online.EmptyHands();
        Ask(machine, new BoardDeed(BoardAct.TakePart, part.Id, Hand: ItemHand()));
        Assert.True(online.Until(() => Board(machine)!.Value.Parts.All(p => p.Id != part.Id)));
        uint item = online.IdOf(online.Held);
        Assert.True(online.Until(() => online.Seen<BoardPartItemComponent>(item) is { } seen && seen.Kind == part.Kind && seen.Value == part.Value));
        Assert.Equal(PlacementKind.Hand, online.Seen<ItemPlacementComponent>(item)!.Value.Kind);

        Ask(machine, new BoardDeed(BoardAct.PlacePart, X: x, Y: y));
        Assert.True(online.Until(() => Board(machine)!.Value.Parts.Any(p => p.Id == part.Id && (p.X, p.Y) == (x, y)) && online.Seen<BoardPartItemComponent>(item) == null));
        Assert.Equal(Entity.Null, online.Held);
    }

    private int ItemHand() => ItemPlacements.ActiveHand(online.Player);

    [Fact]
    public void TheBoardIsPriedOutAndPutBack()
    {
        var machine = OpenMachine();
        int parts = machine.Get<BoardComponent>().Parts.Count;
        online.EmptyHands();
        Ask(machine, new BoardDeed(BoardAct.OpenMount));
        Assert.True(online.Until(() => Bay(machine) is { MountOpen: true }));
        Assert.False(BoardBays.Connected(machine.Get<BoardBayComponent>()));

        online.Hold("Crowbar");
        Ask(machine, new BoardDeed(BoardAct.StartPry));
        Ask(machine, new BoardDeed(BoardAct.PryOut));
        online.Run(20);
        Assert.False(machine.Get<BoardBayComponent>().BoardOut); // it takes its time
        Assert.True(online.Until(() => { Ask(machine, new BoardDeed(BoardAct.PryOut)); return Bay(machine) is { BoardOut: true }; }, 20));
        var board = Entity.Null;
        online.Core.World.Query(new QueryDescription().WithAll<BoardComponent, ItemPlacementComponent>().WithNone<MachineComponent>(), (Entity e) => board = e);
        Assert.Equal(parts, Board(board)!.Value.Parts.Count);

        online.EmptyHands();
        online.Give(board);
        Ask(machine, new BoardDeed(BoardAct.PutBoard));
        Assert.True(online.Until(() => Bay(machine) is { BoardOut: false } && Board(machine)!.Value.Parts.Count == parts));
        Ask(machine, new BoardDeed(BoardAct.ShutMount));
        Assert.True(online.Until(() => Bay(machine) is { MountOpen: false }));
        Assert.True(BoardBays.Connected(machine.Get<BoardBayComponent>()));
    }

    private static BoardPart? Chip(BoardComponent? board) => board?.Parts.FirstOrDefault(p => p.Kind == BoardPartKind.Chip);

    [Fact]
    public void AChipGoesFromOneDeviceToAnother()
    {
        Entity from = online.Spawn("Pda", new Vector3(0.3f, 0f, 0f)), to = online.Spawn("Pda", new Vector3(-0.3f, 0f, 0f));
        Assert.True(online.Until(() => Chip(Board(from)) != null && Chip(Board(to)) != null));
        online.Run(10); // both start up
        var mind = Chip(from.Get<BoardComponent>())!.Mind;
        Assert.NotEqual(Entity.Null, mind);
        online.Hold("Screwdriver");
        Ask(to, new BoardDeed(BoardAct.EjectChip));
        Assert.True(online.Until(() => Chip(Board(to)) == null));
        online.EmptyHands();
        online.Hold("Screwdriver");
        Ask(from, new BoardDeed(BoardAct.EjectChip));
        Assert.True(online.Until(() => Chip(Board(from)) == null));
        var chip = ItemPlacements.In(online.Core.World, online.Player).Single(i => i.Has<BoardPartItemComponent>()); // in the other hand
        online.Give(chip);
        foreach (var tool in ItemPlacements.In(online.Core.World, online.Player).Where(i => i != chip && i.Has<ToolComponent>()).ToList()) tool.Get<ItemPlacementComponent>().Kind = PlacementKind.Floor;
        Ask(to, new BoardDeed(BoardAct.InsertChip));
        Assert.True(online.Until(() => Chip(Board(to)) != null));
        Assert.Equal(mind, Chip(to.Get<BoardComponent>())!.Mind);
    }

    /// <summary>A harmed machine's board says so, drops parts, has loose wires and makes bad contact. A whole one does none of that.</summary>
    [Fact]
    public void HarmReachesTheBoard()
    {
        var machine = Machine();
        const string hook = "integrity";
        float Level(string net) => machine.Get<BoardComponent>().Logic?.Level(net) ?? 0f;
        online.Run(90);
        Assert.False(machine.Has<BadContactComponent>());
        Assert.Equal(3f, Level(hook));
        Assert.Contains(hook, BoardTerminals.Of(online.Core.World, machine).Sources);

        var before = online.System<BoardWorkSystem>().LayoutOf(machine);
        Assert.NotEmpty(before.Parts);
        machine.Add(new BoltedComponent());
        online.System<CarFixtureSystem>().Harm(machine, Vector3.UnitX, 0.9f);
        // One of this many parts and wire ends as good as always gives way.
        Assert.NotNull(machine.Get<BoardComponent>().Wires);
        Assert.True(online.Until(() => machine.Has<BadContactComponent>()), "no bad contact");
        Assert.NotEqual(hook, machine.Get<BadContactComponent>().Net);
        Assert.Equal(0.3f, Level(hook), 0.01f);

        online.System<BoardWorkSystem>().Shake(machine, () => false, () => true);
        Assert.DoesNotContain(machine.Get<BoardComponent>().Wires!, w => w.A.StartsWith("part:") && !w.LooseA || w.B.StartsWith("part:") && !w.LooseB);
        int Items()
        {
            int count = 0;
            online.Core.World.Query(new QueryDescription().WithAll<BoardPartItemComponent>(), (Entity _) => count++);
            return count;
        }
        int left = machine.Get<BoardComponent>().Parts.Count, lay = Items();
        online.System<BoardWorkSystem>().Shake(machine, () => true, () => false);
        Assert.Empty(machine.Get<BoardComponent>().Parts);
        Assert.Equal(lay + left, Items());
        Assert.True(online.Until(() => Board(machine) is { Parts.Count: 0 }), "nobody was told");
        var made = new List<Entity> { machine };
        online.Core.World.Query(new QueryDescription().WithAll<BoardPartItemComponent>(), (Entity e) => made.Add(e));
        foreach (var e in made) online.Core.World.Destroy(e);
    }

    [Fact]
    public void TheServerRefusesWhatCantBeDone()
    {
        var machine = Machine();
        var server = online.System<Asswipe.Server.Systems.BoardServerSystem>();
        string? Try(Entity held, BoardDeed deed) =>
            server.Receive(online.Player, new BoardWorkMessage { Machine = online.IdOf(machine), Held = held == Entity.Null ? 0 : online.IdOf(held), Deed = deed });
        var screw = new BoardDeed(BoardAct.ScrewOut, X: 0);

        online.EmptyHands();
        var elsewhere = online.Spawn("Screwdriver", Vector3.Zero);
        Assert.Equal("that isn't in their hand", Try(elsewhere, screw));
        Assert.Equal("that takes a screwdriver", Try(online.Hold("Crowbar"), screw));
        var driver = online.Hold("Screwdriver");
        Assert.Equal("that isn't in their hand", Try(Entity.Null, screw));
        Assert.Equal("no screw there", Try(driver, screw with { X = 40 }));
        Assert.Equal("the cover is on", Try(driver, new BoardDeed(BoardAct.CutPin, "src:nothing")));
        Assert.Null(Try(driver, screw));
        Assert.Equal("it already is", Try(driver, screw));
        machine.Get<TransformComponent>().Position += new Silk.NET.Maths.Vector3D<double>(30, 0, 0);
        Assert.Equal("too far", Try(driver, screw with { X = 1 }));
        Assert.Equal(1, machine.Get<BoardBayComponent>().ScrewsOut);
    }
}

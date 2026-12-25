using Arch.Core;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Systems;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The logic board's evaluator, and the Arena console's wiring as its prototype file has it.</summary>
public sealed class LogicBoardTests
{
    private static BoardPart Part(string id, BoardPartKind kind, string output, params string[] inputs) =>
        new() { Id = id, Kind = kind, Out = output, In = inputs.ToList() };

    private static Dictionary<string, float> Levels(params (string, float)[] levels) => levels.ToDictionary(l => l.Item1, l => l.Item2);

    [Fact]
    public void ALatchHoldsUntilResetAndAnActuatorFiresOnce()
    {
        // Listed against the flow: the board sorts its parts.
        var board = new LogicBoard(new[] { Part("vend", BoardPartKind.Actuator, "", "armed"), Part("armed", BoardPartKind.Latch, "armed", "set", "reset") });
        var fired = new List<BoardPart>();

        board.Step(Levels(("set", 0.3f)), fired: fired);
        Assert.Empty(fired);
        board.Step(Levels(("set", 1.2f)), fired: fired);
        board.Step(Levels(("set", 0.3f)), fired: fired);
        Assert.Equal("vend", Assert.Single(fired).Id);
        Assert.Equal(1.2f, board.Level("armed"));
        board.Step(Levels(("reset", 1.2f)), fired: fired);
        Assert.Equal(0f, board.Level("armed"));
    }

    [Fact]
    public void ALoopWithoutALatchStaysBounded()
    {
        var board = new LogicBoard(new[] { Part("a", BoardPartKind.Amplifier, "x", "y"), Part("b", BoardPartKind.Amplifier, "y", "x"), Part("s", BoardPartKind.Source, "x") });
        for (int i = 0; i < 1000; i++) board.Step(Levels());
        Assert.True(board.HasUnlatchedLoop);
        Assert.InRange(board.Level("x"), 1f, LogicBoard.MostAmplified);
    }

    [Fact]
    public void AnUnpoweredPartPutsOutNothing()
    {
        var not = Part("not", BoardPartKind.Not, "out", "in");
        not.Power = "power";
        var board = new LogicBoard(new[] { not });
        board.Step(Levels());
        Assert.Equal(0f, board.Level("out"));
        board.Step(Levels(("power", 5f)));
        Assert.Equal(1.2f, board.Level("out"));
    }

    [Fact]
    public void AReaderTakesOnlyItsTokenInAHand()
    {
        var world = World.Create();
        var card = world.Create(new TokenComponent { Kind = "console_key" });
        var hand = world.Create(new HandComponent { Held = card });
        var who = world.Create(new HandsComponent { Hands = new[] { hand } });

        Assert.True(MachineSlotSystem.Holds(who, "console_key"));
        Assert.False(MachineSlotSystem.Holds(who, "coin"));
        World.Destroy(world);
    }

    [Fact]
    public void TheVendingMachineSellsOneItemPerPullOfTheCoinLever()
    {
        var prototypes = new Core().PrototypeManager;
        prototypes.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        var machine = prototypes.TryGetEntityPrototype("VendingMachine")!;
        Assert.True(prototypes.TryCreateComponent("Board", machine.Components["Board"], "test", out var built));
        var board = new LogicBoard(((BoardComponent)built!).Parts);
        var fired = new List<BoardPart>();
        void Run(params (string, float)[] levels)
        {
            for (int i = 0; i < 4; i++) board.Step(Levels(levels), fired: fired);
        }

        Run(("key_a", 1.2f));
        Assert.Empty(fired); // nothing without a coin
        Run(("coin_lever", 1.2f)); // held down: one coin only
        Run(("coin_lever", 1.2f), ("key_a", 1.2f), ("key_b", 1.2f));
        Run(("coin_lever", 1.2f));
        Run(("coin_lever", 1.2f), ("key_b", 1.2f));
        Assert.Equal("vend_a", Assert.Single(fired).Id);
        Run();
        Run(("coin_lever", 1.2f));
        Run(("key_b", 1.2f));
        Assert.Equal(new[] { "vend_a", "vend_b" }, fired.Select(p => p.Id));
        Assert.False(board.HasUnlatchedLoop);
    }

    [Fact]
    public void TheConsoleVendsWhenArmedAndPulled()
    {
        var prototypes = new Core().PrototypeManager;
        prototypes.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        var console = prototypes.TryGetEntityPrototype("MachineConsole")!;
        Assert.True(prototypes.TryCreateComponent("Board", console.Components["Board"], "test", out var built));
        var board = new LogicBoard(((BoardComponent)built!).Parts);
        var fired = new List<BoardPart>();

        board.Step(Levels(("lever", 1.5f)), fired: fired);
        Assert.Empty(fired);
        // One hand: one button at a time, then the lever. Button 2 first does nothing.
        board.Step(Levels(("key_2", 1.2f)), fired: fired);
        board.Step(Levels(("lever", 1.5f)), fired: fired);
        Assert.Empty(fired);
        board.Step(Levels(("key_1", 1.2f)), fired: fired);
        board.Step(Levels(("key_2", 1.2f)), fired: fired);
        board.Step(Levels(("lever", 1.5f)), fired: fired);
        Assert.Equal("vend", Assert.Single(fired).Id);
    }

    [Fact]
    public void ASavedBoardLoadsBackAsItWas()
    {
        var prototypes = new Core().PrototypeManager;
        prototypes.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        var console = prototypes.TryGetEntityPrototype("MachineConsole")!;
        Assert.True(prototypes.TryCreateComponent("Board", console.Components["Board"], "test", out var built));
        string saved = BoardYaml.Write(((BoardComponent)built!).Parts);

        string folder = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(folder, "Saved.yml"),
            "- type: entity\n  id: SavedBoard\n  components:\n" + saved);
        prototypes.LoadPrototypesFromDirectory(folder);
        var copy = prototypes.TryGetEntityPrototype("SavedBoard")!;
        Assert.True(prototypes.TryCreateComponent("Board", copy.Components["Board"], "test", out var again));

        Assert.Equal(saved, BoardYaml.Write(((BoardComponent)again!).Parts));
    }

    [Fact]
    public void AxlesJoinMechanicalPartsAndWiresDoNot()
    {
        // key ~ motor = gear = clutch = dynamo ~ lamp: wires (~) at the ends, axles (=) between, and only the motor needs power.
        var parts = new List<BoardPart>();
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Motor, Id = "motor" }, 0, 0));
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Gear, Id = "gear", Value = 4f }, 1, 0));
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Clutch, Id = "clutch", Max = 3f }, 2, 0));
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Dynamo, Id = "dynamo", Value = 0.5f }, 3, 0));
        var wires = new List<BoardWire>();
        List<BoardPin> Pins() => BoardEditing.Pins(parts, wires, new[] { "key" }, new[] { "lamp" });
        BoardPin Pin(BoardPinKind kind, string part = "") => Pins().Single(p => p.Kind == kind && p.Part == part);
        void Join(BoardPin a, BoardPin b)
        {
            Assert.True(BoardEditing.Lay(ref wires, a, b));
            foreach (var pin in new[] { a, b }) BoardEditing.Solder(ref wires, pin);
        }

        Assert.Equal("motor", Assert.Single(Pins(), p => p.Kind == BoardPinKind.Power).Part);
        Assert.False(BoardEditing.Lay(ref wires, Pin(BoardPinKind.Source), Pin(BoardPinKind.In, "gear")));

        Assert.True(BoardEditing.Lay(ref wires, Pin(BoardPinKind.Out, "motor"), Pin(BoardPinKind.In, "gear")));
        Assert.True(BoardEditing.Carries(Assert.Single(wires))); // no solder on an axle
        Join(Pin(BoardPinKind.Out, "gear"), Pin(BoardPinKind.In, "clutch"));
        Join(Pin(BoardPinKind.Out, "clutch"), Pin(BoardPinKind.In, "dynamo"));
        Join(Pin(BoardPinKind.Source), Pin(BoardPinKind.In, "motor"));
        Join(Pin(BoardPinKind.Out, "dynamo"), Pin(BoardPinKind.Sink));

        var (compiled, aliases) = BoardEditing.Compile(parts, wires);
        var board = new LogicBoard(compiled, aliases);
        board.Step(Levels(("key", 0.5f)));
        Assert.Equal(1f, board.Level("lamp"), 4); // 0.5 x 4 = 2 N, half of it back as volts
        board.Step(Levels(("key", 1.2f)));
        Assert.Equal(1.5f, board.Level("lamp"), 4); // the clutch slips at 3 N
    }

    [Fact]
    public void ASpringPassesNothingBelowItsLimit()
    {
        var board = new LogicBoard(new[] { new BoardPart { Id = "s", Kind = BoardPartKind.Spring, Min = 1f, In = { "push" }, Out = "out" } });
        board.Step(Levels(("push", 0.9f)));
        Assert.Equal(0f, board.Level("out"));
        board.Step(Levels(("push", 1.1f)));
        Assert.Equal(1.1f, board.Level("out"));
    }

    [Fact]
    public void JoinedWiresAreOneNodeAndCuttingSplitsIt()
    {
        var parts = new List<BoardPart>();
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Actuator, Id = "vend" }, 0, 0));
        Assert.False(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Not }, 0, 0));

        var sources = new[] { "key" };
        var sinks = new[] { "lamp", "gauge" };
        var wires = new List<BoardWire>();
        BoardPin Pin(BoardPinKind kind, string net = "", string part = "") => BoardEditing.Pins(parts, wires, sources, sinks)
            .Single(p => p.Kind == kind && p.Net == net && p.Part == part);
        LogicBoard Run()
        {
            var (compiled, aliases) = BoardEditing.Compile(parts, wires);
            var board = new LogicBoard(compiled, aliases);
            board.Step(Levels(("key", 1.2f)));
            return board;
        }

        // A wire is laid, then its end on the board is soldered; hooks hold their ends by themselves.
        void Wire(BoardPin a, BoardPin b)
        {
            Assert.True(BoardEditing.Lay(ref wires, a, b));
            Assert.False(BoardEditing.Lay(ref wires, b, a));
        }

        // key - lamp - gauge - vend, joined end to end in either direction.
        Wire(Pin(BoardPinKind.Sink, "lamp"), Pin(BoardPinKind.Source, "key"));
        Wire(Pin(BoardPinKind.Sink, "lamp"), Pin(BoardPinKind.Sink, "gauge"));
        Wire(Pin(BoardPinKind.In, part: "vend"), Pin(BoardPinKind.Sink, "gauge"));
        Assert.Empty(BoardEditing.Compile(parts, wires).Parts[0].In);
        Assert.False(BoardEditing.Solder(ref wires, Pin(BoardPinKind.Sink, "gauge")));
        Assert.True(BoardEditing.Solder(ref wires, Pin(BoardPinKind.In, part: "vend")));
        Assert.Single(BoardEditing.Compile(parts, wires).Parts[0].In);

        Assert.Equal(1.2f, Run().Level("lamp"));
        Assert.Equal(1.2f, Run().Level("gauge"));

        Assert.True(BoardEditing.CutPin(ref wires, Pin(BoardPinKind.Sink, "gauge")));
        Assert.Equal(1.2f, Run().Level("lamp"));
        Assert.Equal(0f, Run().Level("gauge"));
        Assert.Equal("vend", BoardEditing.Take(ref parts, ref wires, "vend")!.Id);
        Assert.Empty(parts);
    }

    [Fact]
    public void ScreenTextFitsItsColumns()
    {
        var lit = PixelFont.Lit("ab 1").ToList();

        Assert.Equal(15, PixelFont.Columns("ab 1"));
        Assert.All(lit, p => Assert.True(p.X >= 0 && p.X < 15 && p.Y >= 0 && p.Y < PixelFont.Height));
        Assert.DoesNotContain(lit, p => p.X >= 7 && p.X < 12); // the space
    }
}

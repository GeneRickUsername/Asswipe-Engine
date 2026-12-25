using System.Numerics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Machines;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Chips on a board, and the pages they put on screens.</summary>
public sealed class ChipTests
{
    private static PrototypeManager Prototypes()
    {
        var prototypes = new Core().PrototypeManager;
        prototypes.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes"));
        return prototypes;
    }

    private static BoardPart Chip(int width, int height, int turn = 0)
    {
        var pins = Enumerable.Range(0, ChipLayout.PinCount(width, height)).Select(i => new ChipPin { Id = $"p{i}", Way = i == 0 ? ChipPinWay.Power : ChipPinWay.In }).ToList();
        return new BoardPart { Id = "chip", Kind = BoardPartKind.Chip, Chip = "Test", Turn = turn, Shape = new ChipPrototype { ID = "Test", Width = width, Height = height, Pins = pins } };
    }

    [Theory]
    [InlineData(3, 3, 4)]
    [InlineData(4, 3, 6)]
    [InlineData(6, 4, 12)]
    [InlineData(8, 6, 20)]
    public void EverySquareOnTheEdgeHasAPinExceptTheCorners(int width, int height, int pins)
    {
        Assert.Equal(pins, ChipLayout.PinCount(width, height));
        var places = ChipLayout.Pins(width, height, 0);
        Assert.Equal(pins, places.Distinct().Count());
        // Clockwise from the notch: the first is at the top, right of the top left corner.
        Assert.Equal((1.5f - width / 2f) * ChipLayout.Square, places[0].X, 1e-5f);
        Assert.Equal((height - 1) / 2f * ChipLayout.Square, places[0].Y, 1e-5f);
        // A quarter turn takes the top to the right.
        Assert.Equal((height - 1) / 2f * ChipLayout.Square, ChipLayout.Pins(width, height, 1)[0].X, 1e-5f);
    }

    [Fact]
    public void ABigChipTakesSeveralSlotsAndStaysOnTheBoard()
    {
        Assert.Equal((1, 1), BoardEditing.Cells(Chip(4, 3, 1)));
        Assert.Equal((2, 1), BoardEditing.Cells(Chip(6, 4)));
        Assert.Equal((1, 2), BoardEditing.Cells(Chip(6, 4, 1)));
        Assert.Equal((2, 2), BoardEditing.Cells(Chip(8, 6)));

        var parts = new List<BoardPart>();
        Assert.False(BoardEditing.Place(ref parts, Chip(6, 4), BoardEditing.Columns - 1, 0));
        Assert.True(BoardEditing.Place(ref parts, Chip(6, 4), 1, 0));
        Assert.Equal("chip", BoardEditing.PartAt(parts, 2, 0)?.Id);
        Assert.False(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Not }, 2, 0));
        Assert.True(BoardEditing.Place(ref parts, new BoardPart { Kind = BoardPartKind.Not }, 3, 0));
        // Every pin can be clicked, and none is on another part.
        var pins = BoardEditing.Pins(parts, [], [], []);
        foreach (var pin in pins.Where(p => p.Part == "chip")) Assert.Equal(pin, BoardEditing.PinAt(pins, pin.At));
    }

    [Fact]
    public void WiresReachAChipsPins()
    {
        var parts = new List<BoardPart>();
        var wires = new List<BoardWire>();
        BoardEditing.Place(ref parts, Chip(4, 3), 0, 0);
        BoardPin Pin(string net) => BoardEditing.Pins(parts, wires, ["key"], []).Single(p => p.Net == net);
        Assert.True(BoardEditing.Lay(ref wires, Pin("key"), Pin("p2")));
        Assert.Empty(BoardEditing.Compile(parts, wires).Parts[0].Pins);
        Assert.True(BoardEditing.Solder(ref wires, Pin("p2")));
        Assert.Equal("key", Assert.Single(BoardEditing.Compile(parts, wires).Parts[0].Pins, p => p.Key == "p2").Value);
        // Net names, as a prototype has them, mean the same wires.
        var named = Chip(4, 3);
        named.Pins["p2"] = "key";
        Assert.Contains("part:chip:pin:p2", BoardEditing.Wires([named], null, ["key"], []).SelectMany(w => new[] { w.A, w.B }));
    }

    [Fact]
    public void WiresCarryBigNumbersButAmplifiersDont()
    {
        var board = new LogicBoard([new BoardPart { Id = "a", Kind = BoardPartKind.Amplifier, In = ["card"], Out = "loud" }]);
        board.Step(new Dictionary<string, float> { ["card"] = 16_000_001f });
        Assert.Equal(16_000_001f, board.Level("card"));
        Assert.Equal(LogicBoard.MostAmplified, board.Level("loud"));
    }

    [Fact]
    public void EveryKeyOfANumpadCanBePressedAndNothingBesideIt()
    {
        var prototypes = Prototypes();
        Assert.True(prototypes.TryCreateComponent("Numpad", prototypes.TryGetEntityPrototype("FittedNumpad")!.Components["Numpad"], "test", out var built));
        var numpad = (NumpadComponent)built!;
        var size = new Vector2(0.15f, 0.2f);
        Assert.Equal((12, 4), (numpad.Keys.Count, numpad.Rows));
        for (int i = 0; i < numpad.Keys.Count; i++)
        {
            Assert.Equal(i, numpad.KeyAt(new Vector2((i % 3 - 1) * 0.05f, (1.5f - i / 3) * 0.05f), size));
            if (int.TryParse(numpad.Keys[i].Label, out int digit)) Assert.Equal('0' + digit, numpad.Keys[i].Code);
        }
        Assert.Equal(-1, numpad.KeyAt(new Vector2(0.08f, 0f), size));
        Assert.Equal(-1, numpad.KeyAt(new Vector2(0f, -0.11f), size));
    }

    [Fact]
    public void TheVendingMachineIsWiredToItsChip()
    {
        var prototypes = Prototypes();
        var machine = prototypes.TryGetEntityPrototype("VendingMachine")!;
        T Of<T>(string name) { Assert.True(prototypes.TryCreateComponent(name, machine.Components[name], "test", out var built)); return (T)built!; }
        var chip = Assert.Single(Of<BoardComponent>("Board").Parts, p => p.Kind == BoardPartKind.Chip);
        Assert.Equal(prototypes.EnumeratePrototypes<ChipPrototype>().Single(c => c.ID == chip.Chip).Pins.Select(p => p.Id).Order(), chip.Pins.Keys.Order());
        var hooks = Of<MachineHooksComponent>("MachineHooks");
        var vending = Of<VendingComponent>("Vending");
        Assert.Equal(new[] { vending.Left, vending.Price }.Order(), hooks.Gives.Keys.Order());
        Assert.Equal(new[] { vending.Pick, vending.Vend }.Order(), hooks.Takes.Order());
        Assert.All(vending.Slots!, s => Assert.True(s is { Code: > 0, Price: >= 0f } && prototypes.TryGetEntityPrototype(s.Item) != null));
        Assert.Equal(vending.Slots!.Count, vending.Slots.Select(s => s.Code).Distinct().Count());
    }

    [Fact]
    public void TheSameKeyTwiceIsTwoPresses()
    {
        var keys = new CodeQueue();
        keys.Send(5);
        keys.Send(5);
        Assert.Equal([5f, 0f, 5f, 0f, 0f], Enumerable.Range(0, 5).Select(_ => keys.Next()));
    }

    [Fact]
    public void APageFillsInNumbersAndKeepsItsButtons()
    {
        var page = new ScreenPagePrototype
        {
            Values = [PageValueKind.Money, PageValueKind.Note],
            Lines = [new() { Text = "YOU HAVE {0}" }, new() { Text = "{1}" }, new() { Text = "TAKE", Button = 1 }],
        };
        List<ScreenRow> Fill(params float[] values) => ScreenPages.Fill(page, values, 12, 4, (kind, number) => kind == PageValueKind.Money ? $"{number}d" : $"note {number} is a long one with many words");
        var rows = Fill(40f, 7f);
        Assert.Equal(new ScreenRow("YOU HAVE 40d", 0), rows[0]);
        Assert.Equal(4, rows.Count);
        Assert.Equal(new ScreenRow("TAKE", 1), rows[^1]);
        Assert.All(rows, r => Assert.True(r.Text.Length <= 12));
        Assert.Equal("", Fill(40f, 0f)[1].Text);
        // Wired to the wrong thing it shows nonsense, but it doesn't break.
        Assert.Equal(4, Fill(-1.5f, float.MaxValue).Count);
        Assert.Equal(["abcdef", "gh"], ScreenPages.Wrap("abcdefgh", 6));
    }

    [Fact]
    public void TheChipsAndPagesInTheGameFitTogether()
    {
        var prototypes = Prototypes();
        var chips = prototypes.EnumeratePrototypes<ChipPrototype>().ToList();
        var pages = prototypes.EnumeratePrototypes<ScreenPagePrototype>().ToList();
        Assert.NotEmpty(chips);
        Assert.Equal(chips.Count, chips.Select(c => c.Number).Where(n => n > 0).Distinct().Count());
        Assert.Equal(pages.Count, pages.Select(p => p.Number).Where(n => n > 0).Distinct().Count());
        foreach (var chip in chips)
        {
            Assert.InRange(chip.Pins.Count, 1, ChipLayout.PinCount(chip.Width, chip.Height));
            Assert.Equal(chip.Pins.Count, chip.Pins.Select(p => p.Id).Distinct().Count());
            Assert.Single(chip.Pins, p => p.Way == ChipPinWay.Power);
            Assert.True(prototypes.TryGetEntityPrototype(chip.Mind)!.Components.ContainsKey("Chip"));
            Assert.True(prototypes.TryGetEntityPrototype(chip.Item)!.Components.ContainsKey("BoardPartItem"));
        }
        // A chip that draws has a pin to send it on.
        foreach (var chip in chips.Where(c => prototypes.TryGetEntityPrototype(c.Mind)!.Components.ContainsKey("ChipDisplay")))
            Assert.Contains(chip.Pins, p => p.Id == new ChipDisplayComponent().Pin && p.Way == ChipPinWay.Out);

        // A board with a chip can be saved and loaded.
        Assert.True(prototypes.TryCreateComponent("Board", prototypes.TryGetEntityPrototype("Pda")!.Components["Board"], "test", out var built));
        string saved = BoardYaml.Write(((BoardComponent)built!).Parts);
        Assert.Contains("chip: PdaChip", saved);
        Assert.Contains("screen: screen", saved);
    }
}

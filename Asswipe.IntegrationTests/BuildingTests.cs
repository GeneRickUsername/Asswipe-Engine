using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Prototypes.Tools;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Building by hand: the shipped steps lead somewhere, make nothing out of nothing, and the cursor finds the right place.</summary>
public sealed class BuildingTests
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        foreach (string folder in new[] { "Blocks", "Building", "Tools", "Entities" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });

    private static IEnumerable<BuildStepPrototype> Steps => Loaded.Value.EnumeratePrototypes<BuildStepPrototype>();
    private static BuildMaterialPrototype Material(string id) => Loaded.Value.Index<BuildMaterialPrototype>(id);

    /// <summary>kg of a substance.</summary>
    private static float Mass(IReadOnlyDictionary<string, int> of, string substance) =>
        of.Where(m => Material(m.Key).Of == substance).Sum(m => Material(m.Key).Kg * m.Value);

    [Fact]
    public void EverythingAStepNamesExists()
    {
        Assert.NotEmpty(Steps);
        foreach (var step in Steps)
        {
            foreach (string material in step.Uses.Keys.Concat(step.Gives.Keys).Concat(step.Undo?.Gives?.Keys.ToArray() ?? [])) Material(material);
            Assert.True(step.Uses.Count <= 1 && (step.Uses.Count + step.Needs.Count > 0 || step.Shell == ShellWork.Fit), $"{step.ID} takes one material or a tool");
            if (!step.Item)
            {
                foreach (string block in new[] { step.From, step.To }.Where(b => b.Length > 0)) Assert.NotNull(Loaded.Value.TryIndex<BlockPrototype>(block));
                continue;
            }
            if (step.To.Length == 0) continue;
            Assert.Equal(step.To, Loaded.Value.SpawnFromPrototype(step.To).Get<BuildPartComponent>().Id);
            Assert.True(Loaded.Value.TryIndex<BuildMaterialPrototype>(step.From) != null || Loaded.Value.TryGetEntityPrototype(step.From) != null, step.From);
        }
        foreach (var material in Loaded.Value.EnumeratePrototypes<BuildMaterialPrototype>())
        {
            var stack = Loaded.Value.SpawnFromPrototype(material.Item).Get<BuildMaterialComponent>();
            Assert.Equal(material.ID, stack.Material);
            Assert.InRange(stack.Count, 1, material.Stack);
        }
    }

    /// <summary>What a thing is made of is all that went into it and never came out, so every way to it has to agree, and so does the way back.</summary>
    [Theory]
    [InlineData("Metal")]
    [InlineData("Glass")]
    [InlineData("Motor")]
    public void NothingIsMadeOutOfNothing(string substance)
    {
        var mass = new Dictionary<string, float> { [string.Empty] = 0f, [PanelSocketsComponent.BuildId] = 0f };
        foreach (var material in Loaded.Value.EnumeratePrototypes<BuildMaterialPrototype>()) mass[material.ID] = material.Of == substance ? material.Kg : 0f;
        var left = Steps.Where(s => s is { Mends: 0f, Unbolts: false }).ToList(); // what mends something stays in it
        while (left.Count > 0)
        {
            var step = left.FirstOrDefault(s => mass.ContainsKey(s.From));
            Assert.True(step != null, $"nothing leads to {string.Join(", ", left.Select(s => s.From))}");
            left.Remove(step!);
            float used = Mass(step!.Uses, substance), from = mass[step.From] * step.Takes, after = from + used - Mass(step.Gives, substance);
            if (step.Shell != ShellWork.None) continue; // these work on parts of it
            if (step.To.Length == 0) Assert.Equal(0f, after, 0.001f);
            // The sheets on a girder are counted on their own.
            else if (step.Side is BuildSide.None or BuildSide.Seam && !mass.TryAdd(step.To, after)) Assert.Equal(mass[step.To], after, 0.001f);
            if (step.Undo == null) continue;
            float back = Mass(step.Undo.Gives ?? step.Uses, substance);
            float inIt = step.Side is BuildSide.None or BuildSide.Seam ? after - from : used;
            // A material that was built in only comes back by itself when nothing else is said.
            if (step.Undo.Gives != null && Loaded.Value.TryIndex<BuildMaterialPrototype>(step.From) != null) inIt += from;
            Assert.True(MathF.Abs(back - inIt) < 0.001f, $"undoing {step.ID} gives {back} kg of the {inIt} kg {substance} in it");
        }
    }

    /// <summary>A machine is the same machine before and after, so what was put in is found again from there.</summary>
    [Fact]
    public void WhatIsFittedInAMachineComesOutAgain()
    {
        var catalog = new BuildCatalog(Steps);
        foreach (var step in Steps.Where(s => s.Shell != ShellWork.None && s.Undo != null))
            Assert.Contains(catalog.OnItem(step.From), m => m.Undo && m.Step == step);
    }

    [Fact]
    public void EveryStepCanBeDoneWithShippedTools()
    {
        var rules = Loaded.Value.Index<ToolRulesPrototype>(ToolRulesPrototype.DefaultId);
        var tools = new[] { "HammerItem", "Crowbar", "Screwdriver", "KnifeItem", "MetalSaw", "WeldingTorch", "Wrench" }
            .Select(t => Loaded.Value.SpawnFromPrototype(t))
            .Select(t => t.Get<Asswipe.Shared.Components.Tools.ToolComponent>().Ratings).Append(rules.BareHand).ToList();
        foreach (var needs in Steps.Where(s => s.Uses.Count == 0).Select(s => s.Needs).Concat(Steps.Where(s => s.Undo != null).Select(s => s.Undo!.Needs)))
            Assert.Contains(tools, t => ToolFit.Of(t, needs, rules).Able);
    }

    [Fact]
    public void ACoveredBlockKeepsItsSheetsAndOnlyWeldedOnesHoldAir()
    {
        var catalog = new BlockCatalog(id => Loaded.Value.TryIndex<BlockPrototype>(id));
        var grid = new BlockGrid();
        var cell = new BlockCell(-3, 5, 40);
        grid[cell] = new Block(grid.TypeOf("Girder"), BlockSide.Down);
        int bare = catalog.ShapeAt(grid, cell).Boxes.Length;
        var skin = new BlockSkin().WithCover(BlockSide.East, true);
        grid.SetDetail(cell, skin.Value);
        Assert.Equal(bare + 1, catalog.ShapeAt(grid, cell).Boxes.Length);
        Assert.Equal(BlockPassage.Leak, catalog.Passage(grid, cell, BlockSide.East));
        Assert.Equal(BlockPassage.Open, catalog.Passage(grid, cell, BlockSide.West));
        Assert.Equal(0.02f, catalog.LeakArea(grid, cell, BlockSide.East), 0.0001f);
        grid.SetDetail(cell, skin.WithWeld(BlockSide.East, true).Value);
        Assert.Equal(BlockPassage.Sealed, catalog.Passage(grid, cell, BlockSide.East));
        Assert.Equal(new BlockSkin(), new BlockSkin(grid.DetailAt(cell)).WithCover(BlockSide.East, false)); // the weld goes with it

        grid[cell] = new Block(grid.TypeOf("Frame"), BlockSide.Down);
        Assert.Equal(0, grid.DetailAt(cell));

        var all = new BlockSkin();
        for (int s = 0; s < BlockSides.Count; s++) all = all.WithCover((BlockSide)s, true).WithWeld((BlockSide)s, true);
        Assert.Equal(BlockSkin.Whole, all);
    }

    private static BuildAim.Spot? Aim(BlockGrid grid, Vector3 from, Vector3 to, Func<BuildAim.Spot, string, bool> fits) =>
        BuildAim.Find(grid, new BlockCatalog(id => Loaded.Value.TryIndex<BlockPrototype>(id)), from, to - from, 20f, fits, _ => true);

    /// <summary>A floor of one plate at (0, 0, 0), looked at from above.</summary>
    [Fact]
    public void AFloorGoesOnBesideItself()
    {
        var grid = new BlockGrid { [new BlockCell(0, 0, 0)] = default };
        grid[new BlockCell(0, 0, 0)] = new Block(grid.TypeOf("Plate"), BlockSide.Down);
        var eye = new Vector3(0.5f, 1.6f, 0.5f);

        var beside = Aim(grid, eye, new Vector3(1.4f, 0f, 0.5f), (_, block) => block.Length == 0);
        Assert.Equal((new BlockCell(1, 0, 0), BlockSide.Down), (beside!.Value.Cell, beside.Value.Side));
        // On the plate there is no room for another, and three cells off nothing to fix it to.
        Assert.Null(Aim(grid, eye, new Vector3(0.6f, 0f, 0.5f), (_, block) => block.Length == 0));
        Assert.Null(Aim(grid, eye with { X = 3.5f }, new Vector3(3.5f, 0f, 0.5f), (_, block) => block.Length == 0));
        // The plate itself, for a step that is about plates.
        Assert.Equal(new BlockCell(0, 0, 0), Aim(grid, eye, new Vector3(0.6f, 0f, 0.5f), (_, block) => block == "Plate")!.Value.Cell);
    }

    /// <summary>A wall stands on the edge of the floor, in the cell outside it.</summary>
    [Fact]
    public void AWallStandsOnTheEdge()
    {
        var grid = new BlockGrid();
        grid[new BlockCell(0, 0, 0)] = new Block(grid.TypeOf("Plate"), BlockSide.Down);
        var wall = Aim(grid, new Vector3(0.5f, 0.8f, 0.5f), new Vector3(1f, 0.7f, 0.5f), (_, block) => block.Length == 0)!.Value;
        Assert.Equal((new BlockCell(1, 0, 0), BlockSide.West), (wall.Cell, wall.Side));
        Assert.True(BuildAim.Fixed(grid, new BlockCatalog(id => Loaded.Value.TryIndex<BlockPrototype>(id)), wall.Cell, wall.Side));
    }

    /// <summary>The side of a girder that faces whoever looks at it.</summary>
    [Fact]
    public void AGirderIsWorkedOnFromOutside()
    {
        var grid = new BlockGrid();
        grid[new BlockCell(2, 0, 0)] = new Block(grid.TypeOf("Girder"), BlockSide.Down);
        var side = Aim(grid, new Vector3(0.5f, 0.5f, 0.5f), new Vector3(2f, 0.5f, 0.5f), (_, block) => block == "Girder")!.Value;
        Assert.Equal((new BlockCell(2, 0, 0), BlockSide.West), (side.Cell, side.Side));
        // Something that doesn't go into it goes on it.
        var on = Aim(grid, new Vector3(0.5f, 0.5f, 0.5f), new Vector3(2f, 0.5f, 0.5f), (_, block) => block.Length == 0)!.Value;
        Assert.Equal((new BlockCell(1, 0, 0), BlockSide.East), (on.Cell, on.Side));
    }

    /// <summary>Parts of a car go on each other, though none of them is solid.</summary>
    [Theory]
    [InlineData("Axle")]
    [InlineData("TubeFrame")]
    [InlineData("Engine")]
    public void AWheelGoesOnAPartOfACar(string on)
    {
        var grid = new BlockGrid();
        grid[new BlockCell(0, 0, 0)] = new Block(grid.TypeOf(on), BlockSide.West);
        var spot = Aim(grid, new Vector3(3f, 0.6f, 0.5f), new Vector3(0.9f, 0.5f, 0.5f), (_, block) => block.Length == 0)!.Value;
        Assert.Equal((new BlockCell(1, 0, 0), BlockSide.West), (spot.Cell, spot.Side));
    }

    /// <summary>What carries a car goes on its sides, and turns its own top away from there.</summary>
    [Theory]
    [InlineData("Tread")]
    [InlineData("MechLeg")]
    [InlineData("HoverPad")]
    public void TreadsLegsAndPadsGoOnAFrame(string part)
    {
        Assert.Contains(Steps, s => s.From.Length == 0 && s.To == part && s.Undo != null);
        var grid = new BlockGrid();
        grid[new BlockCell(0, 0, 0)] = new Block(grid.TypeOf("TubeFrame"), BlockSide.Down);
        var spot = Aim(grid, new Vector3(3f, 0.6f, 0.5f), new Vector3(0.9f, 0.5f, 0.5f), (_, block) => block.Length == 0)!.Value;
        Assert.Equal((new BlockCell(1, 0, 0), BlockSide.West), (spot.Cell, spot.Side));
    }
}

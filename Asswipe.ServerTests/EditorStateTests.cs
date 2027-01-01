using Asswipe.Shared.Editor;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>The copies that undo in the editors works with, and single fields written to a prototype.</summary>
public sealed class EditorStateTests
{
    private sealed class Part { public string Name = ""; public List<int> Holes = []; public Dictionary<string, Part> Children = []; }

    private static Part Tree() => new() { Name = "hull", Holes = [1, 2], Children = { ["wing"] = new Part { Name = "wing", Holes = [3] } } };

    [Fact]
    public void ACopySharesNothing()
    {
        var part = Tree();
        var copy = StateCopy.Of(part);
        Assert.True(StateCopy.Same(part, copy));
        part.Children["wing"].Holes.Add(4);
        Assert.False(StateCopy.Same(part, copy));
        Assert.Single(copy.Children["wing"].Holes);
    }

    [Fact]
    public void AFieldIsSetAndTheRestIsKept()
    {
        string[] block = ["- type: Motion", "  speed: 1.5   # m/s", "  height: 2"];
        var merged = EntityFieldAuthoring.Merge(block, "Motion", 0, new Dictionary<string, string> { ["speed"] = "3", ["sway"] = "0.1" });
        Assert.Equal(["- type: Motion", "  sway: 0.1", "  speed: 3   # m/s", "  height: 2"], merged);
    }

    [Fact]
    public void AMissingComponentIsMade()
        => Assert.Equal(["  - type: Motion", "    speed: 3"], EntityFieldAuthoring.Merge([], "Motion", 2, new Dictionary<string, string> { ["speed"] = "3" }));

    private sealed class CycleNode { public string Name = ""; public CycleNode? Next; }

    [Fact]
    public void StateCopyHandlesCyclesComparersAndSets()
    {
        var a = new CycleNode { Name = "a" };
        var b = new CycleNode { Name = "b", Next = a };
        a.Next = b;
        var aCopy = StateCopy.Of(a);
        Assert.True(StateCopy.Same(a, aCopy));
        Assert.NotSame(a, aCopy);
        Assert.Same(aCopy, aCopy.Next!.Next);

        var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Hull"] = 1 };
        var dictCopy = StateCopy.Of(dict);
        Assert.True(dictCopy.ContainsKey("hull"));

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b" };
        var setCopy = StateCopy.Of(set);
        set.Add("c");
        set.Remove("c"); // increments internal _version without changing contents
        Assert.True(StateCopy.Same(set, setCopy));
        Assert.True(setCopy.Contains("A"));
    }
}

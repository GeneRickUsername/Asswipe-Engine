using System.Numerics;
using Asswipe.Shared.Editor;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class CraftTreeTests
{
    private static CraftNode Part(int id, int parent) => new() { PartId = id, ParentPartId = parent };

    [Fact]
    public void ABranchIsAPartAndAllBelowIt()
    {
        CraftNode[] parts = [Part(1, -1), Part(2, 1), Part(3, 2), Part(4, 1), Part(5, -1)];
        Assert.Equal([2, 3], CraftTree.Branch(parts, [2]).Order());
        Assert.Equal([1, 2, 3, 4], CraftTree.Branch(parts, [1]).Order());
        Assert.Equal(1, CraftTree.Top(parts, 3));
    }

    [Fact]
    public void RerootingTurnsOnlyTheLinksOnTheWay()
    {
        CraftNode[] parts = [Part(1, -1), Part(2, 1), Part(3, 2), Part(4, 1)];
        Assert.True(CraftTree.Reroot(parts, 3));
        Assert.Equal([2, 3, -1, 1], parts.Select(p => p.ParentPartId));
        Assert.Equal(4, CraftTree.Branch(parts, [3]).Count);
        Assert.False(CraftTree.Reroot(parts, 3));
    }

    [Fact]
    public void PartsWithoutAParentGoToTheNearest()
    {
        CraftNode[] parts = [Part(1, -1), Part(2, -1), Part(3, -1)];
        CraftTree.AttachNearest(parts, 1, _ => true, p => (new Vector3(p.PartId * 3f), new Vector3(p.PartId * 3f + 1f)));
        Assert.Equal([-1, 1, 2], parts.Select(p => p.ParentPartId));
    }

    [Fact]
    public void HistoryGoesBackAndForth()
    {
        var history = new EditHistory<int>(2);
        int now = 0;
        foreach (int next in new[] { 1, 2, 3 }) { history.Push(now); now = next; }
        Assert.True(history.TryUndo(() => 3, out now));
        Assert.Equal(2, now);
        Assert.True(history.TryUndo(() => 2, out now));
        Assert.Equal(1, now);
        Assert.False(history.TryUndo(() => 1, out _));
        Assert.True(history.TryRedo(() => 1, out now));
        Assert.Equal(2, now);
        history.Push(now);
        Assert.False(history.CanRedo);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(90f, 0f)]
    [InlineData(35f, 120f)]
    public void ATurnedPartStillMeetsTheNodeFaceToFace(float pitch, float yaw)
    {
        var nodes = FactorySnapMath.GenerateDefaultNodes(new Vector3(1f, 2f, 3f));
        var parent = nodes.First(n => n.Name == "back");
        var turn = Quaternion.CreateFromYawPitchRoll(yaw * MathF.PI / 180f, pitch * MathF.PI / 180f, 0f);
        FactorySnapMath.ComputeNodeSnapTransform(Vector3.Zero, Quaternion.Identity, parent, nodes, turn, false, out var at, out var rot, out var where, out var normal);
        Assert.Contains(nodes, n => Vector3.Distance(at + Vector3.Transform(n.LocalPosition, rot), where) < 1e-3f && Vector3.Dot(Vector3.Transform(n.LocalNormal, rot), normal) < -0.999f);
    }

    [Fact]
    public void NodesSitOnTheModel()
    {
        // A wall half way in on the right, and nothing anywhere else.
        var nodes = FactorySnapMath.FitToSurface(FactorySnapMath.GenerateDefaultNodes(Vector3.One * 2f),
            [(new(0.5f, -5f, -5f), new(0.5f, 5f, -5f), new(0.5f, 0f, 9f))]);
        Assert.Contains(nodes, n => n.Name == "right" && MathF.Abs(n.LocalPosition.X - 0.5f) < 1e-3f);
        Assert.DoesNotContain(nodes, n => n.Name == "top");
    }
}

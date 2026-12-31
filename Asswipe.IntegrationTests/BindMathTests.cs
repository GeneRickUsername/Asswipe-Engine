using System.Numerics;
using Asswipe.Shared.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The maths of a bind: where two surfaces touch, how the contact slides, and what holds them there.</summary>
public sealed class BindMathTests
{
    [Fact]
    public void ClosestPointIsWhereTheBladesCross()
    {
        var (a, b) = BindMath.Closest(Vector3.Zero, Vector3.UnitX, new(0.25f, -0.5f, 0.1f), new(0.25f, 0.5f, 0.1f));
        Assert.Equal(0.25f, a, 3);
        Assert.Equal(0.5f, b, 3);
    }

    [Fact]
    public void ContactSlidesNoFasterThanItMay()
    {
        Assert.Equal(0.25f, BindMath.Slide(0.2f, 1f, 0.05f, 1f), 4);
        Assert.Equal(0.21f, BindMath.Slide(0.2f, 0.21f, 0.05f, 1f), 4);
        Assert.Equal(0.1f, BindMath.Slide(0.2f, 0f, 0.05f, 0.5f), 4);
    }

    [Fact]
    public void NormalKeepsItsSideAndSurvivesParallelBlades()
    {
        Assert.Equal(Vector3.UnitZ, BindMath.Normal(Vector3.UnitX, Vector3.UnitY, new(0.1f, 0f, 1f)));
        Assert.Equal(-Vector3.UnitZ, BindMath.Normal(Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ));
        Assert.Equal(Vector3.UnitY, BindMath.Normal(Vector3.UnitX, new(1f, 0.01f, 0f), Vector3.UnitY));
    }

    [Theory]
    [InlineData(0.01f, 0f)]   // overlapping
    [InlineData(0.2f, 0.4f)]  // a gap
    [InlineData(-0.05f, -1f)] // passed through each other
    public void CorrectionBringsTheSurfacesToJustTouch(float apart, float control)
    {
        Vector3 a = Vector3.UnitZ * apart, b = Vector3.Zero;
        var (moveA, moveB) = BindMath.Correct(a, b, Vector3.UnitZ, 0.06f, control);
        Assert.Equal(0.06f, (a + moveA - b - moveB).Z, 4);
    }

    [Fact]
    public void GripStopsTheContactFromSlidingOff()
    {
        Vector3 a = new(0.3f, 0f, 0.06f), b = Vector3.Zero;
        var (moveA, moveB) = BindMath.Correct(a, b, Vector3.UnitZ, 0.06f, 0f);
        Assert.Equal(0.3f, (a + moveA - b - moveB).X, 4);
        (moveA, moveB) = BindMath.Correct(a, b, Vector3.UnitZ, 0.06f, 0f, caught: true);
        Assert.Equal(0f, (a + moveA - b - moveB).X, 4);
    }

    [Fact]
    public void WhoeverHasTheControlGivesWayLess()
    {
        var (a, b) = BindMath.Correct(Vector3.Zero, Vector3.Zero, Vector3.UnitZ, 0.1f, 0.5f);
        Assert.True(a.Length() < b.Length());
        (a, _) = BindMath.Correct(Vector3.Zero, Vector3.Zero, Vector3.UnitZ, 0.1f, 1f);
        Assert.Equal(0f, a.Length(), 5);
    }

    [Fact]
    public void GripIsStrongTipIsWeakAndHeavyBeatsLight()
    {
        Assert.Equal(3f, BindMath.Leverage(0f, 6f), 4);
        Assert.Equal(-3f, BindMath.Leverage(1f, 6f), 4);
        Assert.Equal(1f, BindMath.Weight(2f, 1f, 1f, 3f), 4);
        Assert.Equal(-1f, BindMath.Weight(1f, 2f, 1f, 3f), 4);
        Assert.Equal(3f, BindMath.Weight(100f, 1f, 1f, 3f), 4);
    }
}

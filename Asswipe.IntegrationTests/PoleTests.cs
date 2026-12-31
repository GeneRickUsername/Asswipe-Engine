using System.Numerics;
using Asswipe.Shared.Extensions;
using Xunit;

public class PoleTests
{
    [Fact]
    public void ExplicitPoleWinsOverOppositeStartingPlanes()
    {
        var settings = new FabrikSolver.TwoBoneSettings
        {
            HasPole = true, Pole = Vector3.UnitY, KeepCurrentPlane = true, MaxBend = MathF.PI
        };
        Vector3[] joints = [Vector3.Zero, Vector3.UnitZ, Vector3.UnitX];
        var target = 1.5f * Vector3.UnitX;
        FabrikSolver.SolveTwoBone(joints, [1f, 1f], target, settings, [], 1e-5f, out _);
        var elbow = joints[1];
        Assert.True(elbow.Y > 0f);
        joints[1] = -Vector3.UnitZ;
        FabrikSolver.SolveTwoBone(joints, [1f, 1f], target, settings, [], 1e-5f, out _);
        Assert.True(Vector3.Distance(elbow, joints[1]) < 1e-5f);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void StraightLimbFoldsTowardPole(float side)
    {
        Vector3[] joints = [Vector3.Zero, Vector3.UnitX, 2 * Vector3.UnitX];
        var target = 1.5f * Vector3.UnitX;
        var pole = side * Vector3.UnitY;
        FabrikSolver.Solve(joints, [1f, 1f], target, 48, 1e-5f, pole: pole);
        FabrikSolver.ApplyPole(joints, pole);
        Assert.True(Vector3.Distance(joints[2], target) < 1e-4f);
        Assert.True(joints[1].Y * side > 0.6f);
        Assert.Equal(1f, joints[1].Length(), 4);
        Assert.Equal(1f, Vector3.Distance(joints[1], joints[2]), 4);
    }
}

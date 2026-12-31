using System.Numerics;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The math of a space that moves in another one.</summary>
public sealed class ShipFlightTests
{
    private static Quaternion<double> About(double x, double y, double z, double angle) => Quaternion<double>.CreateFromAxisAngle(Vector3D.Normalize(new Vector3D<double>(x, y, z)), angle);

    [Fact]
    public void ThereAndBackIsTheSamePlace()
    {
        var a = new SpacePose(new(8000, 12, -400), About(1, 2, 3, 0.7));
        var b = new SpacePose(new(-50, 1, 9), About(0, 1, -1, 2.0));
        var p = new Vector3D<double>(3, 1.5, -20);
        Assert.InRange((a.Back.Of(a.Of(p)) - p).Length, 0, 1e-9);
        Assert.InRange((a.Then(b).Of(p) - b.Of(a.Of(p))).Length, 0, 1e-9);
        Assert.InRange((Vector3D.Transform(p, a.Matrix) - a.Of(p)).Length, 0, 1e-9);
    }

    [Fact]
    public void AShipComesOutTheSameInOneStepOrMany()
    {
        // Straight, and turning without a push: exact. Pushing in a turn: nearly.
        var start = new ShipMotion(default, About(0, 1, 0, 0.5), new(0, 0, -20), default, new Vector3(1, 0, -4));
        var turning = start with { Push = default, Turning = new Vector3(0, 0.3f, 0.1f) };
        var both = turning with { Push = new Vector3(0, 0, -4) };
        ShipMotion Steps(ShipMotion from, double seconds, int steps) { for (int i = 0; i < steps; i++) from = from.After(seconds / steps); return from; }
        Assert.InRange((Steps(start, 10, 600).Position - start.After(10).Position).Length, 0, 1e-6);
        Assert.InRange((Steps(turning, 10, 600).Position - turning.After(10).Position).Length, 0, 1e-6);
        Assert.InRange((Steps(both, 10, 100).Position - Steps(both, 10, 6000).Position).Length, 0, 0.1);
        Assert.Equal(400.0, new ShipMotion(default, Quaternion<double>.Identity, new(0, 0, 20), default, new Vector3(0, 0, 4)).After(10).Position.Z, 1e-9);
    }

    [Fact]
    public void AHullTurnsAboutItsMiddle()
    {
        var ship = new ShipMotion(default, About(0, 1, 0, Math.PI / 2), new(1, 0, 0), new Vector3(0, 2, 0), default);
        var nose = new Vector3D<double>(0, 0, -4);
        var moved = (new SpacePose(ship.After(1e-4).Position, ship.After(1e-4).Rotation).Of(nose) - new SpacePose(ship.Position, ship.Rotation).Of(nose)) * 1e4;
        Assert.InRange((moved - ship.VelocityAt(nose)).Length, 0, 0.01);
    }

    [Fact]
    public void TheCrewFeelsTheEnginesTheOtherWayButNeverMoreThanAllowed()
    {
        Vector3 felt = new TurningFrame(new Vector3(0, 0, -4.905f), default, 1f).PullAt(default);
        Assert.Equal(0.5f, felt.Z, 1e-3f);
        Assert.Equal(1f, new TurningFrame(new Vector3(0, 0, -40), default, 1f).PullAt(default).Length(), 1e-3f);
    }

    [Fact]
    public void AHullKnowsWhoIsInIt()
    {
        var hull = new ShipHull(new Vector3(0, 1.4f, 0), new Vector3(2.5f, 1.8f, 4));
        Assert.True(hull.Holds(new(0, 1, 3.9)));
        Assert.False(hull.Holds(new(0, 1, 4.1)));
        Assert.True(hull.Holds(new(0, 1, 4.1), 0.5));
        Assert.True(hull.Meets(new Vector3(0, 1, 20), -Vector3.UnitZ, 30));
        Assert.False(hull.Meets(new Vector3(0, 1, 20), -Vector3.UnitZ, 10));
        Assert.False(hull.Meets(new Vector3(5, 1, 20), -Vector3.UnitZ, 30));
        Assert.All(hull.Facing(new Vector3(0, 0, -5), 4), p => Assert.Equal(-4f, p.Z));
        Assert.Equal(16, hull.Facing(new Vector3(0, 0, -5), 4).Count());
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.2f, 0f)]
    [InlineData(-1.5f, -1f)]
    [InlineData(0.725f, 0.5f)]
    public void ALeverHasAMiddle(float level, float share) => Assert.Equal(share, new ShipDriveComponent { Full = 1.2f, Least = 0.25f }.Share(level), 1e-3f);
}

/// <summary>A flight in the running game.</summary>
public sealed class ShipPlayTests(ShipRun fixture) : IClassFixture<ShipRun>
{
    [Fact] public void ItIsSeenAndBoarded() { fixture.Run.Assert("load"); fixture.Run.Assert("drawn"); fixture.Run.Assert("aboard"); }

    [Fact] public void ItLiesOnWhatPulls() => fixture.Run.Assert("lies");

    [Fact] public void ItsLeversFlyIt() { fixture.Run.Assert("up"); fixture.Run.Assert("crew"); fixture.Run.Assert("turn"); }

    [Fact] public void SolidThingsStopIt() => fixture.Run.Assert("stopped");

    [Fact] public void WhoStepsOffKeepsItsSpeed() => fixture.Run.Assert("off");
}

public sealed class ShipRun
{
    public readonly ScenarioRun Run = new("ship", ScenarioRun.Timeout(8));
}

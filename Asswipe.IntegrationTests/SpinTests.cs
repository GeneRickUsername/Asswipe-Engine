using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What is felt in places that spin, and machines that make gravity in them.</summary>
public sealed class SpinTests
{
    private static readonly Vector3 Spin = new(0f, 3f * TurningFrame.TurnPerMinute, 0f);
    private static readonly TurningFrame Ring = new(Vector3.Zero, Spin);
    private static readonly Vector3D<double> Rim = new(0, 0, 100);

    [Fact]
    public void ARingPullsOutwardMoreAtItsRim()
    {
        Vector3 pull = Ring.PullAt(Rim);
        Assert.InRange(pull.Z, 0.99f, 1.02f);
        Assert.Equal(0f, new Vector2(pull.X, pull.Y).Length(), 1e-5f);
        Assert.Equal(pull.Z * 0.5f, Ring.PullAt(Rim * 0.5).Z, 1e-4f);
        Assert.Equal(pull, Ring.PullAt(Rim + new Vector3D<double>(0, 40, 0)));
        Assert.Equal(Vector3.Zero, Ring.PullAt(new Vector3D<double>(0, 7, 0)));
    }

    /// <summary>The design doc: 1.3 g and 0.7 g for someone who runs at 5 m/s.</summary>
    [Fact]
    public void RunningWithTheSpinIsHeavierAndAgainstItLighter()
    {
        Vector3 with = Vector3.Normalize(Vector3.Cross(Spin, Vector3.UnitZ)) * 5f;
        float still = Ring.PullAt(Rim).Z;
        Assert.InRange(still + Ring.Drift(with).Z / TurningFrame.Gravity, 1.28f, 1.36f);
        Assert.InRange(still + Ring.Drift(-with).Z / TurningFrame.Gravity, 0.66f, 0.74f);
        Assert.Equal(Vector3.Zero, Ring.Drift(Vector3.UnitY * 5f));
    }

    /// <summary>Nothing really pulls: seen from outside, whatever is let go of flies straight on.</summary>
    [Fact]
    public void AThrowIsAStraightLineFromOutside()
    {
        var (at, velocity) = (new Vector3(0, 0, 98), new Vector3(-9, 4, -6));
        Vector3 outside = velocity + Vector3.Cross(Spin, at), from = at;
        const float dt = 0.0005f;
        for (float t = 0; t < 1.5f; t += dt)
        {
            velocity += (Ring.PullAt(at.ToDouble()) * TurningFrame.Gravity + Ring.Drift(velocity)) * dt;
            at += velocity * dt;
        }
        Vector3 seen = Vector3.Transform(at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Spin.Y * 1.5f));
        Assert.True(Vector3.Distance(seen, from + outside * 1.5f) < 0.05f, $"{seen} instead of {from + outside * 1.5f}");
    }

    [Fact]
    public void AShipsCrewFeelsNoMoreThanItsMost()
    {
        var ship = new TurningFrame(new Vector3(0, 0, -40), Spin * 10f, 1f);
        Assert.Equal(1f, ship.PullAt(new Vector3D<double>(3, 1, 5)).Length(), 1e-3f);
        Assert.Equal(TurningFrame.Gravity, ship.Drift(new Vector3(0, 0, 90)).Length(), 1e-2f);
    }

    [Fact]
    public void AMachineHoldsAgainstTheSpin()
    {
        var map = new SpaceMap(8000);
        map.Set(1, Vector3.Zero);
        map.Move(1, Ring);
        var at = map.Middle(1) + Rim;
        var field = new GravityField { Spaces = map };
        Assert.InRange(field.At(at).Z, 0.99f, 1.02f);
        Assert.NotEqual(Vector3.Zero, field.DriftAt(at, Vector3.UnitX));
        Assert.Equal(Vector3.Zero, field.DriftAt(default, Vector3.UnitX)); // another space
        field.Set([], [new GravityRoom(at, Quaternion.Identity, new Vector3(4f), 0.5f, 1f)]);
        Assert.True(Vector3.Distance(-Vector3.UnitY * 0.5f, field.At(at)) < 1e-4f);
        Assert.Equal(Vector3.Zero, field.DriftAt(at, Vector3.UnitX));
        map.Still();
        Assert.Equal(Vector3.Zero, field.At(at + new Vector3D<double>(0, 50, 0)));
    }
}

/// <summary>The ring station in the running game.</summary>
public sealed class SpinPlayTests(SpinRun fixture) : IClassFixture<SpinRun>
{
    [Fact] public void OneStandsAndRunsOnTheInsideOfTheRing() { fixture.Run.Assert("load"); fixture.Run.Assert("stand"); fixture.Run.Assert("run"); }

    [Fact] public void TheWalkCycleFollowsTheWayWalked() => fixture.Run.Assert("gait");

    [Fact] public void WalkingAcrossTheRingTakesBreathToo() => fixture.Run.Assert("stamina");

    [Fact] public void AJumpDrifts() => fixture.Run.Assert("jump");

    [Fact] public void TheSkyGoesRound() => fixture.Run.Assert("sky");

    [Fact] public void AMachineMakesItsOwnGravity() { fixture.Run.Assert("machine"); fixture.Run.Assert("machine.off"); }
}

public sealed class SpinRun
{
    public readonly ScenarioRun Run = new("spin", ScenarioRun.Timeout(8));
}

using System.Numerics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Gravity at a point, and bodies that stand the way it pulls.</summary>
public sealed class GravityTests : IClassFixture<GravityRun>
{
    private readonly ScenarioRun _run;

    public GravityTests(GravityRun fixture) => _run = fixture.Run;

    private static readonly Quaternion OnItsSide = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"{actual} instead of {expected}");

    private static Vector3D<double> V(double x, double y, double z) => new(x, y, z);

    [Fact]
    public void NothingPullsWhereNothingMakesGravity() => Assert.Equal(Vector3.Zero, new GravityField().At(V(5000, 20, -3)));

    [Fact]
    public void AMoonWinsNearItAndNothingPullsBetweenWorlds()
    {
        var field = new GravityField();
        field.Set([new(V(0, 0, 0), 1f, 10000), new(V(9000, 0, 0), 0.17f, 2000)], []);
        Near(-Vector3.UnitX, field.At(V(6000, 0, 0)));
        Near(Vector3.UnitX * 0.17f, field.At(V(8000, 0, 0))); // in reach of both
        Near(Vector3.Zero, field.At(V(0, 20000, 0)));
    }

    [Fact]
    public void TheSmallerMachineWinsAndTheEdgeIsGradual()
    {
        var field = new GravityField();
        field.Set([], [new(V(0, 0, 0), OnItsSide, new Vector3(2f), 0.5f, 1f), new(V(0, 0, 0), Quaternion.Identity, new Vector3(10f), 2f, 1f)]);
        Near(Vector3.UnitX * 0.5f, field.At(V(0, 0, 0)));
        Near(-Vector3.UnitY * 2f, field.At(V(5, 0, 0)));
        Near(Vector3.Zero, field.At(V(20, 0, 0)));
        Near(-Vector3.UnitY, field.At(V(9.5, 0, 0)));
        Vector3 before = field.At(V(-12, 0, 0));
        for (double x = -12; x < 12; x += 0.01)
        {
            Vector3 now = field.At(V(x, 0, 0));
            Assert.True(Vector3.Distance(before, now) < 0.05f, $"jumps at {x}");
            before = now;
        }
    }

    [Fact]
    public void AHeadingIsTheSameOnFloorsWallsAndCeilings()
    {
        foreach (var up in (Vector3[])[Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ])
            for (float yaw = -3f; yaw <= 3f; yaw += 0.5f)
            {
                Vector3 forward = CombatMovementSystem.Forward(up, yaw);
                Assert.Equal(0f, Vector3.Dot(forward, up), 1e-4f);
                Assert.Equal(yaw, CombatMovementSystem.YawOf(up, forward), 1e-3f);
                // A little lean must not swing it round.
                Vector3 leaning = Vector3.Normalize(up + new Vector3(0.01f, 0.008f, -0.012f));
                Assert.True(Vector3.Dot(CombatMovementSystem.Forward(leaning, yaw), forward) > 0.99f, $"{up} {yaw}");
            }
        Near(new Vector3(MathF.Sin(0.7f), 0f, MathF.Cos(0.7f)), CombatMovementSystem.Forward(Vector3.UnitY, 0.7f));
    }

    [Fact]
    public void ABodyTurnsOverAtALimitedSpeed()
    {
        Vector3 up = Vector3.UnitY;
        int steps = 0;
        for (; steps < 100 && Vector3.Dot(up, -Vector3.UnitY) < 0.99999f; steps++) up = Vector3.Normalize(Vector3.Transform(up, Upright.Toward(up, -Vector3.UnitY, Vector3.UnitX, 0.1f)));
        Assert.InRange(steps, 31, 33);
    }

    [Fact] public void ARoomOnItsSideCanBeStoodAndWalkedIn() { _run.Assert("load"); _run.Assert("side.stand"); _run.Assert("side.walk"); }

    [Fact] public void ThingsAndBloodFallOntoTheWall() { _run.Assert("side.drop"); _run.Assert("side.blood"); }

    [Fact] public void SomeoneKnockedDownOnAWallGetsUpOnIt() => _run.Assert("side.getup");

    [Fact] public void WithoutTheMachineTheyFallBackDown() => _run.Assert("back");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

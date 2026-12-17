using System.Numerics;
using Asswipe.Client.Systems.Editor;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Rotation widgets compose quaternions and the Euler conversion round-trips, so no pose collapses at gimbal lock.</summary>
public sealed class RotationGizmoTests
{
    private const float Deg = MathF.PI / 180f;

    private static float Gap(Quaternion a, Quaternion b) => 1f - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));

    [Fact]
    public void QuarterTurnThenAnotherAxisMatchesTheComposedRotation()
    {
        var gizmo = new TransformGizmo { Local = false };
        var rot = gizmo.Turn(Quaternion.Identity, 1, 90f); // world Y, then world X: the classic gimbal-lock path
        rot = gizmo.Turn(rot, 0, 90f);
        var expected = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 90 * Deg), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 90 * Deg));
        Assert.True(Gap(rot, expected) < 1e-5f);
        // Still free to turn about the third axis afterwards (no axis collapsed).
        var z = gizmo.Turn(rot, 2, 30f);
        Assert.True(Gap(z, rot) > 1e-3f);
    }

    [Fact]
    public void LocalAxesFollowTheRotationAfterAQuarterTurn()
    {
        var gizmo = new TransformGizmo { Local = true };
        var rot = gizmo.Turn(Quaternion.Identity, 0, 90f);
        rot = gizmo.Turn(rot, 1, 90f);
        var expected = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 90 * Deg),
            Quaternion.CreateFromAxisAngle(Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 90 * Deg)), 90 * Deg));
        Assert.True(Gap(rot, expected) < 1e-5f);
    }

    [Theory]
    [InlineData(90f, 10f, 20f)]
    [InlineData(90f, 0f, 0f)]
    [InlineData(-90f, 30f, 45f)]
    [InlineData(35f, -120f, 170f)]
    public void EulerRoundTripKeepsTheRotation(float pitch, float yaw, float roll)
    {
        var q = Quaternion.CreateFromYawPitchRoll(yaw * Deg, pitch * Deg, roll * Deg);
        var e = QuaternionExtensions.ToEulerZYX(q);
        Assert.True(Gap(q, Quaternion.CreateFromYawPitchRoll(e.Y, e.X, e.Z)) < 1e-5f);
    }
}

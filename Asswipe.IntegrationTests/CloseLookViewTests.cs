using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Items;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the eyes see of an item held up to them (pure maths).</summary>
public sealed class CloseLookViewTests
{
    private static readonly Vector3 Eyes = new(0f, 1.7f, 0.15f);

    private static readonly TransformComponent[] Bodies =
    [
        new() { Position = new(3, 0, -2) },
        // Upside down and turned, far from the middle of the world.
        new() { Position = new(500_000, 20, 9), Rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(1f, 0.4f, 3f)) }
    ];

    [Theory]
    [InlineData(16f / 9f, 0.09f, 0.16f)]
    [InlineData(9f / 16f, 0.09f, 0.16f)]
    [InlineData(16f / 9f, 0.4f, 0.11f)]
    [InlineData(9f / 16f, 0.4f, 0.11f)]
    public void TheWholeItemIsInViewFacingTheEyes(float aspect, float wide, float high)
    {
        foreach (var body in Bodies)
        {
            var look = new CloseLookComponent { Size = new(wide, high), Center = new(0f, 0.02f, 0.01f) };
            var camera = CloseLookView.Camera(in body, Eyes, 20f, in look, aspect);
            var (at, turn, _) = CloseLookView.Item(in camera, in look, Vector3.One);
            var back = Quaternion.Inverse(camera.Rotation);
            float tan = MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
            foreach (float x in new[] { -wide / 2f, wide / 2f })
                foreach (float y in new[] { -high / 2f, high / 2f })
                {
                    var corner = at + Vector3.Transform(look.Center + new Vector3(x, y, 0f), turn).ToDouble();
                    var seen = Vector3.Transform((corner - camera.Position).ToFloat(), back);
                    Assert.InRange(seen.X / -seen.Z, -tan * aspect, tan * aspect);
                    Assert.InRange(seen.Y / -seen.Z, -tan, tan);
                    Assert.Equal(-look.Distance, seen.Z, 0.001f);
                    Assert.True(seen.X * x > 0f && seen.Y * y > 0f, "it is upside down or mirrored");
                }
            Assert.Equal(1f, Vector3.Dot(Vector3.Transform(Vector3.UnitZ, turn), Vector3.Transform(Vector3.UnitZ, camera.Rotation)), 0.001f);
        }
    }

    [Fact]
    public void TheEyesLookAheadAndALittleDown()
    {
        var camera = CloseLookView.Camera(in Bodies[0], Eyes, 20f, new CloseLookComponent(), 1.6f);
        var gaze = Vector3.Transform(-Vector3.UnitZ, camera.Rotation);
        Assert.Equal(0f, gaze.X, 0.001f);
        Assert.Equal(-MathF.Sin(20f * MathF.PI / 180f), gaze.Y, 0.001f);
        Assert.True(gaze.Z > 0f);
        Assert.True(Vector3.Transform(Vector3.UnitY, camera.Rotation).Y > 0.9f);
    }

    [Fact]
    public void ATurnedItemShowsItsSide()
    {
        var look = new CloseLookComponent { TurnDegrees = new(0f, 90f, 0f) };
        var camera = CloseLookView.Camera(in Bodies[0], Eyes, 0f, in look, 1.6f);
        var along = Vector3.Transform(Vector3.UnitZ, CloseLookView.Item(in camera, in look, Vector3.One).Turn);
        Assert.Equal(1f, MathF.Abs(Vector3.Dot(along, Vector3.Transform(Vector3.UnitX, camera.Rotation))), 0.001f);
    }
}

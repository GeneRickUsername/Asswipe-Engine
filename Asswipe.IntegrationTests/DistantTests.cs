using System.Numerics;
using Asswipe.Client.Context;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Effects;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Prototypes.Graphics;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Kilometres from the world's origin, on the other side of a small planet, all looks as it does at the origin.</summary>
public sealed class DistantTests(DistantRun fixture) : IClassFixture<DistantRun>
{
    private const float Height = 1080f;

    [Fact] public void NothingShakesThere() { fixture.Run.Assert("load"); fixture.Run.Assert("steady"); }
    [Fact] public void StarsArePoints() => fixture.Run.Assert("stars");
    [Fact] public void StarsAreInFocusWhenLookedAt() => fixture.Run.Assert("sharp");
    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(fixture.Run.Results.TryGetValue("script", out var r) && !r.Pass, r.Detail);

    /// <summary>A point goes to its place in the picture, and from there back to where it was, to a small part of a pixel.</summary>
    [Fact]
    public void ThePictureIsExactFarFromTheOrigin()
    {
        var random = new Random(5);
        Vector3D<double> Way() => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5));
        for (int i = 0; i < 200; i++)
        {
            var (eye, forward) = (Way() * 8000.0, Way());
            var fromEye = CameraSystem.ViewFromEye(forward, Vector3D<double>.UnitY, 1.2, 16.0 / 9.0, 0.05, 10000.0);
            (RenderFrameContext.Eye, RenderFrameContext.ViewFromEye) = (eye, fromEye);
            var point = eye + forward * 3.0 + Way();
            // Measured from something near the camera, as what is drawn is.
            var origin = eye + Way();
            var drawn = Vector4.Transform(new Vector4((point - origin).ToFloat(), 1f), RenderFrameContext.ViewProjectionFrom(origin));
            var exact = Vector4D.Transform(new Vector4D<double>(point - eye, 1.0), fromEye);
            var off = new Vector2((float)(drawn.X / drawn.W - exact.X / exact.W), (float)(drawn.Y / drawn.W - exact.Y / exact.W)) * Height;
            Assert.True(off.Length() < 0.02f, $"{off.Length()} pixels off");

            Assert.True(CameraSystem.FromPicture(fromEye, out var back));
            var there = Vector4.Transform(new Vector4(drawn.X / drawn.W, drawn.Y / drawn.W, drawn.Z / drawn.W, 1f), back);
            var place = new Vector3(there.X, there.Y, there.Z) / there.W;
            Assert.True(Vector3.Distance(place, (point - eye).ToFloat()) < 1e-4f, $"{Vector3.Distance(place, (point - eye).ToFloat()) * 1000f} mm off");
        }
    }

    /// <summary>Walking on a planet turns a body by very little each frame, but toward the new up all the same.</summary>
    [Theory]
    [InlineData(1e-6f)]
    [InlineData(8e-6f)]
    [InlineData(1e-3f)]
    public void SmallTurnsGoTheRightWay(float angle)
    {
        Vector3 up = Vector3.UnitY, wanted = new(MathF.Sin(angle), MathF.Cos(angle), 0f);
        var turned = Vector3.Transform(up, Upright.Toward(up, wanted, Vector3.UnitX, 0.1f));
        Assert.True(Vector3.Distance(turned, wanted) < angle * 0.1f, $"{Vector3.Distance(turned, wanted)} off after {angle}");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    public void FocusedOnTheSkyAllBehindIsSharp(float aiming)
    {
        var rules = new PictureEffectsPrototype();
        Assert.Equal(0f, CameraFocusSystem.Of(rules, CameraFocusSystem.Furthest, aiming).Z);
        Assert.True(CameraFocusSystem.Of(rules, 10f, aiming).Z > 0f);
    }
}

/// <summary>One run of the scenario, shared by the tests of the class.</summary>
public sealed class DistantRun
{
    public readonly ScenarioRun Run = new("distant", ScenarioRun.Timeout(8));
}

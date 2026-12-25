using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The operating camera frames the machine's panel (pure maths, no physics or GPU).</summary>
public sealed class MachineViewTests
{
    private static readonly TransformComponent AtOrigin = new()
    { Position = new Vector3D<double>(0, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One };

    private static readonly MachineComponent Panel = new();

    /// <summary>Every panel corner is inside the view's frustum.</summary>
    private static void AssertFramed(in MachineView.View view, in TransformComponent t, in MachineComponent m, float aspect)
    {
        var (anchor, _, right, up, half) = MachineView.Panel(in t, in m);
        float tanV = MathF.Tan(view.FieldOfView * MathF.PI / 360f);
        var inverse = Quaternion.Inverse(view.Rotation);
        foreach (var x in new[] { -half.X, half.X })
            foreach (var y in new[] { -half.Y, half.Y })
            {
                var p = Vector3.Transform((anchor - view.Position).ToFloat() + right * x + up * y, inverse);
                Assert.True(p.Z < 0f, "corner is behind the camera");
                Assert.InRange(p.X / -p.Z, -tanV * aspect, tanV * aspect);
                Assert.InRange(p.Y / -p.Z, -tanV, tanV);
            }
    }

    [Theory]
    [InlineData(16f / 9f)]
    [InlineData(4f / 3f)]
    [InlineData(21f / 9f)]
    [InlineData(9f / 16f)]
    public void ThePanelFitsTheScreenAtAnyShape(float aspect)
    {
        var view = MachineView.Frame(AtOrigin, Panel, aspect);
        AssertFramed(view, AtOrigin, Panel, aspect);
        Assert.InRange(view.FieldOfView, Panel.ViewFov - 0.01f, MachineView.MaxFov + 0.01f);
    }

    [Fact]
    public void TheCameraIsCloseUpInFrontOfTheMiddleAndLooksStraightAtIt()
    {
        var tilted = Panel;
        tilted.PanelNormal = new Vector3(0f, 0.6f, 0.8f);
        foreach (var m in new[] { Panel, tilted })
        {
            var view = MachineView.Frame(AtOrigin, m, 16f / 9f);
            var off = (view.Position - m.PickCenter.ToDouble()).ToFloat();
            Assert.True(Vector3.Distance(off, m.PanelNormal * MachineView.Distance) < 1e-4f, $"{off}");
            Assert.True(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, view.Rotation), m.PanelNormal) > 0.9999f);
            AssertFramed(view, AtOrigin, m, 16f / 9f);
        }
    }

    [Fact]
    public void ATurnedMachineIsFramedFromItsFront()
    {
        var t = AtOrigin;
        t.Position = new Vector3D<double>(3, 0, -2);
        t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        var view = MachineView.Frame(in t, Panel, 16f / 9f);
        AssertFramed(view, in t, Panel, 16f / 9f);
        Assert.True(view.Position.X > 3.4f);
    }
}

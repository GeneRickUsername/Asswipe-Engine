using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The operating camera frames the machine's panel (pure maths, no physics or GPU).</summary>
public sealed class MachineViewTests
{
    private static readonly TransformComponent AtOrigin = new()
    { Position = new Vector3D<double>(0, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One };

    private static readonly MachineComponent Panel = new();
    private static readonly Vector3D<double> Neck = new(0, 1.55, 0.9);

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
        var view = MachineView.Frame(AtOrigin, Panel, Neck, Vector3.UnitY, aspect, null);
        AssertFramed(view, AtOrigin, Panel, aspect);
        Assert.InRange(view.FieldOfView, Panel.ViewFov - 0.01f, MachineView.ShoulderFov + 0.01f);
    }

    [Fact]
    public void TheCameraLooksAtThePanelOverTheRightShoulder()
    {
        var view = MachineView.Frame(AtOrigin, Panel, Neck, Vector3.UnitY, 16f / 9f, null);
        var toPanel = Vector3.Normalize((Panel.PickCenter.ToDouble() - view.Position).ToFloat());
        Assert.True(Vector3.Dot(toPanel, Vector3.Transform(-Vector3.UnitZ, view.Rotation)) > 0.999f);
        Assert.True(view.Position.X > 0f, "right of the middle");
        Assert.True(view.Position.Y > Panel.PickCenter.Y, "looking down");
        Assert.True(view.Position.Z >= Neck.Z, "behind the operator");
    }

    [Fact]
    public void ATurnedMachineIsFramedFromItsFront()
    {
        var t = AtOrigin;
        t.Position = new Vector3D<double>(3, 0, -2);
        t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        var view = MachineView.Frame(in t, Panel, new Vector3D<double>(3.9, 1.55, -2), Vector3.UnitY, 16f / 9f, null);
        AssertFramed(view, in t, Panel, 16f / 9f);
        Assert.True(view.Position.X > 3.5f);
    }

    [Fact]
    public void AnOperatorOffToTheSideStillSeesThePanelFromInFront()
    {
        var view = MachineView.Frame(AtOrigin, Panel, new Vector3D<double>(1.6, 1.55, 0), Vector3.UnitY, 16f / 9f, null);
        var out_ = Vector3.Normalize((view.Position - Panel.PickCenter.ToDouble()).ToFloat());
        Assert.True(Vector3.Dot(out_, Vector3.UnitZ) >= MathF.Cos(MachineView.MaxLean * MathF.PI / 180f) - 1e-4f);
        AssertFramed(view, AtOrigin, Panel, 16f / 9f);
    }

    [Fact]
    public void AWallBehindPullsTheCameraInAndWidensTheView()
    {
        var free = MachineView.Frame(AtOrigin, Panel, Neck, Vector3.UnitY, 0.62f, null);
        var walled = MachineView.Frame(AtOrigin, Panel, Neck, Vector3.UnitY, 0.62f, new WallAt(0.1f));
        Assert.True(((walled.Position - Panel.PickCenter.ToDouble()).ToFloat()).Length() < ((free.Position - Panel.PickCenter.ToDouble()).ToFloat()).Length());
        Assert.True(walled.FieldOfView > free.FieldOfView);
        AssertFramed(walled, AtOrigin, Panel, 0.62f);
    }

    /// <summary>Every ray hits a wall this far along it.</summary>
    private sealed class WallAt(float distance) : IWorldQuery
    {
        public bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
        {
            hit = new WorldHit { Distance = distance };
            return distance <= maxDistance;
        }
    }
}

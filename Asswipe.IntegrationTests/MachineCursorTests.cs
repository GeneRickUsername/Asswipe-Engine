using Asswipe.Engine.Extensions;
using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The panel cursor: picking controls and turning its travel into their values (no physics or GPU).</summary>
public sealed class MachineCursorTests
{
    private static readonly TransformComponent AtOrigin = new()
    { Position = new Vector3D<double>(0, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One };

    // An upright panel facing +Z, centred 1.2 m up.
    private static readonly MachineComponent Panel = new();

    private static MachineControlComponent Lever() => new()
    {
        Kind = ControlKind.Lever, Axis = Vector3.UnitX, Pivot = new(0, 1.2f, 0), Handle = new(0, 1.2f, 0.25f),
        Min = -40f, Max = 40f,
    };

    private static float Hold(ref MachineControlComponent c, Vector2 from, Vector2 to)
    {
        var op = new MachineOperatorComponent { Cursor = from };
        MachineCursor.Begin(ref op, Entity.Null, ref c, AtOrigin, Panel);
        Assert.Equal(c.Kind == ControlKind.Button ? c.Max : c.Value, c.Target); // nothing jumps on taking hold
        op.Cursor = to;
        MachineCursor.Drag(ref op, ref c, AtOrigin, Panel);
        return c.Target;
    }

    [Fact]
    public void TheCursorStaysOnThePanelAndMouseUpMovesItUp()
    {
        var half = Panel.PanelHalfSize;
        var up = MachineCursor.Move(Vector2.Zero, new Vector2(0, -100), half);
        Assert.True(up.Y > 0f);
        Assert.Equal(half, MachineCursor.Move(Vector2.Zero, new Vector2(100000, -100000), half));
    }

    [Fact]
    public void ALeverPointingOutOfThePanelFollowsTheCursorDownAndStopsAtItsEnd()
    {
        var c = Lever();
        MachineJoint.Initialize(ref c);
        float pulled = Hold(ref c, Vector2.Zero, new Vector2(0, -0.05f)); // the grip travels down as it comes toward you
        Assert.InRange(pulled, 11f, 12f); // 0.05 m at 0.25 m radius
        Assert.Equal(40f, Hold(ref c, Vector2.Zero, new Vector2(0, -1f)));
    }

    [Fact]
    public void AKnobTurnsWithTheCursorsAngleAboutIt()
    {
        var c = new MachineControlComponent
        { Kind = ControlKind.Rotary, Axis = Vector3.UnitZ, Pivot = new(0, 1.2f, 0), Handle = new(0, 1.2f, 0.02f), Min = -135f, Max = 135f };
        MachineJoint.Initialize(ref c);
        Assert.Equal(90f, Hold(ref c, new Vector2(0.05f, 0), new Vector2(0, 0.05f)), 2);
    }

    [Fact]
    public void ThePickIsWhatTheCursorIsSeenOver()
    {
        var eye = new Vector3(0, 1.2f, 2f);
        var grip = new Vector3(0, 1.2f, 0.25f);
        Assert.True(float.IsFinite(MachineCursor.Miss(eye.ToDouble(), new Vector3D<double>(0, 1.2f, 0), grip.ToDouble(), 0.04f)));
        Assert.False(float.IsFinite(MachineCursor.Miss(eye.ToDouble(), new Vector3D<double>(0.3f, 1.2f, 0), grip.ToDouble(), 0.04f)));
    }
}

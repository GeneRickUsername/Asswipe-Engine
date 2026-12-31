using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Machines;

/// <summary>Where a machine's control and its grip are, for a given value.</summary>
public static class MachineControlGeometry
{
    public static bool Turns(ControlKind kind) => kind is ControlKind.Lever or ControlKind.Rotary or ControlKind.Joystick;

    private static Quaternion StickTurn(in MachineControlComponent c, float pitchDeg)
    {
        const float deg = MathF.PI / 180f;
        var pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchDeg * deg);
        var roll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -c.RollValue * deg);
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, c.TwistValue * deg);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(yaw, roll), pitch));
    }

    /// <summary>The grip in the machine's space: carried round the pivot (lever, rotary, joystick) or along the axis (button, slider).</summary>
    public static Vector3 LocalHandle(in MachineControlComponent c, float value)
    {
        if (c.Kind == ControlKind.Joystick)
            return c.Pivot + Vector3.Transform(c.Handle - c.Pivot, StickTurn(in c, value));
        Vector3 axis = Unit(c.Axis);
        return Turns(c.Kind)
            ? c.Pivot + Vector3.Transform(c.Handle - c.Pivot, Quaternion.CreateFromAxisAngle(axis, value * MathF.PI / 180f))
            : c.Handle + axis * value;
    }

    public static Vector3D<double> ToWorld(in TransformComponent machine, Vector3 local) =>
        machine.Position + Vector3.Transform(local * machine.Scale, machine.Rotation).ToDouble();

    /// <summary>World position and rotation of the control's model.</summary>
    public static (Vector3D<double> Position, Quaternion Rotation) Pose(in TransformComponent machine, in MachineControlComponent c)
    {
        Vector3 axis = Unit(c.Axis);
        var turn = c.Kind == ControlKind.Joystick
            ? StickTurn(in c, c.Value)
            : Turns(c.Kind) ? Quaternion.CreateFromAxisAngle(axis, c.Value * MathF.PI / 180f) : Quaternion.Identity;
        Vector3 local = Turns(c.Kind) ? c.Pivot : c.Pivot + axis * c.Value;
        // Mount first, then the control's own turn, then the machine's.
        var rotation = Quaternion.Concatenate(Quaternion.Concatenate(MapMath.Euler(c.MountDegrees), turn), machine.Rotation);
        return (ToWorld(in machine, local), Quaternion.Normalize(rotation));
    }

    private static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : Vector3.UnitX;
}

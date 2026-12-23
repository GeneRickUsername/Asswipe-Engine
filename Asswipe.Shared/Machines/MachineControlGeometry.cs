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
    public static bool Turns(ControlKind kind) => kind is ControlKind.Lever or ControlKind.Rotary;

    /// <summary>The grip in the machine's space: carried round the pivot (lever, rotary) or along the axis (button, slider).</summary>
    public static Vector3 LocalHandle(in MachineControlComponent c, float value)
    {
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
        var turn = Turns(c.Kind) ? Quaternion.CreateFromAxisAngle(axis, c.Value * MathF.PI / 180f) : Quaternion.Identity;
        Vector3 local = Turns(c.Kind) ? c.Pivot : c.Pivot + axis * c.Value;
        // Mount first, then the control's own turn, then the machine's.
        var rotation = Quaternion.Concatenate(Quaternion.Concatenate(MapMath.Euler(c.MountDegrees), turn), machine.Rotation);
        return (ToWorld(in machine, local), Quaternion.Normalize(rotation));
    }

    private static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : Vector3.UnitX;
}

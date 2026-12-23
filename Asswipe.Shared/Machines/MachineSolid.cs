using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>The box that makes a machine solid, wherever it is put.</summary>
public static class MachineSolid
{
    /// <summary>Its middle and half size in the machine's space turned by its Transform, or false when it has none.</summary>
    public static bool TryBox(in TransformComponent t, in MachineComponent m, out Vector3D<double> center, out Vector3 half)
    {
        half = m.SolidSize * 0.5f;
        center = t.Position + Vector3.Transform(m.SolidCenter, t.Rotation).ToDouble();
        return half is { X: > 0f, Y: > 0f, Z: > 0f };
    }
}

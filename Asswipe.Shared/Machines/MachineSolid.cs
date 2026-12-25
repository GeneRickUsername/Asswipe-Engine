using System.Numerics;
using Silk.NET.Maths;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Furniture;

namespace Asswipe.Shared.Machines;

/// <summary>The box that makes a machine or a chair solid, wherever it is put. What tumbles about has none until it lies still.</summary>
public static class MachineSolid
{
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent, TransformComponent>().WithNone<TumblingComponent>();
    private static readonly QueryDescription Seats = new QueryDescription().WithAll<ChairComponent, TransformComponent>().WithNone<TumblingComponent>();

    public delegate void Visitor(Entity entity, Vector3D<double> center, Quaternion rotation, Vector3 half);

    /// <summary>Every such box in a world.</summary>
    public static void Each(World world, Visitor visit)
    {
        world.Query(in Machines, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            if (TryBox(t, m, out var center, out var half)) visit(e, center, t.Rotation, half);
        });
        world.Query(in Seats, (Entity e, ref ChairComponent c, ref TransformComponent t) =>
        {
            if (Chairs.TryBox(t, c, out var center, out var half)) visit(e, center, t.Rotation, half);
        });
    }

    /// <summary>Its middle and half size in the machine's space turned by its Transform, or false when it has none.</summary>
    public static bool TryBox(in TransformComponent t, in MachineComponent m, out Vector3D<double> center, out Vector3 half)
    {
        half = m.SolidSize * 0.5f;
        center = t.Position + Vector3.Transform(m.SolidCenter, t.Rotation).ToDouble();
        return half is { X: > 0f, Y: > 0f, Z: > 0f };
    }
}

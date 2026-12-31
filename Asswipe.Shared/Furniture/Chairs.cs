using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Silk.NET.Maths;

namespace Asswipe.Shared.Furniture;

/// <summary>Where things are on a chair.</summary>
public static class Chairs
{
    public static bool IsChair(Entity e) => e.IsAlive() && e.Has<ChairComponent>() && e.Has<TransformComponent>();

    /// <summary>It sits in a chair with a belt, so nothing throws it out.</summary>
    public static bool Buckled(Entity body) =>
        body.Has<SeatedComponent>() && body.Get<SeatedComponent>().Chair is var chair && IsChair(chair) && chair.Get<ChairComponent>().Buckle;

    private static Vector3D<double> World(in TransformComponent t, Vector3 local) => t.Position + Vector3.Transform(local, t.Rotation).ToDouble();

    /// <summary>The top of the seat in the world.</summary>
    public static Vector3D<double> Seat(in TransformComponent t, in ChairComponent c) => World(t, c.Seat);

    /// <summary>Where the origin of someone who sits there is: under the seat, level with the chair's feet.</summary>
    public static Vector3D<double> Place(in TransformComponent t, in ChairComponent c) => World(t, c.Seat with { Y = 0f });

    /// <summary>The box that makes it solid, or false when it has none.</summary>
    public static bool TryBox(in TransformComponent t, in ChairComponent c, out Vector3D<double> center, out Vector3 half)
    {
        half = c.SolidSize * 0.5f;
        center = World(t, c.SolidCenter);
        return half is { X: > 0f, Y: > 0f, Z: > 0f };
    }
}

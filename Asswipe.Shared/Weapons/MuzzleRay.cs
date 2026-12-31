using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Weapons;

/// <summary>The barrel socket in the most recently presented frame.</summary>
public readonly record struct MuzzleRay(Vector3D<double> Origin, Vector3 Direction)
{
    public bool Valid => double.IsFinite(Origin.X + Origin.Y + Origin.Z) &&
        MathF.Abs(Direction.LengthSquared() - 1f) < 0.001f;
}

public record struct GetMuzzleEvent(Entity Shooter, Entity Item)
{
    public MuzzleRay Ray;
}

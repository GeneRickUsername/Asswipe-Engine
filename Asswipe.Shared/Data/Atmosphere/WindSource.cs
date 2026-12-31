using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Shared.Data.Atmosphere;

/// <summary>
/// An opening that air blows through: toward it on the side the air comes from, and away from it on the other. The wind gets weaker
/// with distance as the air comes from everywhere around.
/// </summary>
public struct WindSource
{
    /// <summary>The middle of the opening, in the world (m).</summary>
    public Vector3D<double> At;
    /// <summary>The way the air goes through it. Zero for a mouth, which air goes into from all around.</summary>
    public Vector3 Way;
    /// <summary>m^2.</summary>
    public float Area;
    /// <summary>m/s in the opening. Below 0 a mouth blows out instead of drawing in.</summary>
    public float Speed;
    /// <summary>kg/m^3 of the air.</summary>
    public float Density;

    /// <summary>The wind (m/s) at a point.</summary>
    public readonly Vector3 WindAt(in Vector3D<double> point)
    {
        Vector3 toward = (At - point).ToFloat();
        float square = toward.LengthSquared(), distance = MathF.Sqrt(square);
        float speed = Speed * MathF.Min(1f, Area / (MathF.Tau * MathF.Max(square, 1e-4f)));
        Vector3 straight = distance > 1e-3f ? toward / distance : Way;
        if (Way == Vector3.Zero) return straight * speed;
        if (Vector3.Dot(straight, Way) < 0f) straight = -straight;
        // In the opening itself it all goes the same way.
        float inside = MathF.Min(1f, Area / (MathF.Tau * MathF.Max(square, 1e-4f)));
        return Vector3.Normalize(Vector3.Lerp(straight, Way, inside)) * speed;
    }
}

using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>A box in which a gravity machine pulls toward the box's own floor (-Y), whatever is outside.</summary>
/// <param name="Strength">In g.</param>
/// <param name="Border">How deep inside the box its pull is full (m).</param>
public readonly record struct GravityRoom(Vector3D<double> Center, Quaternion Rotation, Vector3 Half, float Strength, float Border)
{
    public Vector3 Pull => Vector3.Transform(-Vector3.UnitY, Rotation) * Strength;

    public float Volume => 8f * Half.X * Half.Y * Half.Z;

    /// <summary>How much of the pull there is somewhere: 0 at the edge and outside, 1 past the border.</summary>
    public float ShareAt(in Vector3D<double> at)
    {
        Vector3 inside = Half - Vector3.Abs(Vector3.Transform((at - Center).ToFloat(), Quaternion.Inverse(Rotation)));
        float deep = MathF.Min(inside.X, MathF.Min(inside.Y, inside.Z));
        if (deep <= 0f) return 0f;
        // Someone standing on the floor of a low box still has to get all of it.
        float border = MathF.Min(Border, MathF.Min(Half.X, MathF.Min(Half.Y, Half.Z)));
        if (deep >= border) return 1f;
        float share = deep / border;
        return share * share * (3f - 2f * share);
    }
}

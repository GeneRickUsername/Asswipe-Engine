using System.Numerics;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>Which way a standing body points when up is not +Y.</summary>
public static class Upright
{
    /// <summary>
    /// Bodies are tilted from +Y by way of this direction. A turn can't be worked out for exactly one up, the opposite of
    /// this, and no floor, wall or ceiling faces that way.
    /// </summary>
    private static readonly Vector3 By = new(0.36f, 0.8f, 0.48f);

    private static readonly Quaternion ToBy = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, By);

    /// <summary>The turn from +Y to <paramref name="up"/>. Headings are measured after it.</summary>
    public static Quaternion Tilt(Vector3 up) => Vector3.Dot(up, Vector3.UnitY) >= 0.999999f
        ? Quaternion.Identity
        : Quaternion.Normalize(Quaternion.Concatenate(ToBy, QuaternionExtensions.CreateFromTwoVectors(By, up)));

    /// <summary>The part of a direction that is along the floor.</summary>
    public static Vector3 Level(Vector3 v, Vector3 up) => v - up * Vector3.Dot(v, up);

    /// <summary>Two directions along the floor, at right angles.</summary>
    public static (Vector3 Side, Vector3 Along) Floor(Vector3 up)
    {
        var tilt = Tilt(up);
        return (Vector3.Transform(Vector3.UnitX, tilt), Vector3.Transform(Vector3.UnitZ, tilt));
    }

    /// <summary>The turn of something that stands upright and faces a direction as well as it can.</summary>
    public static Quaternion Facing(Vector3 up, Vector3 to)
    {
        var tilt = Tilt(up);
        var flat = Vector3.Transform(to, Quaternion.Inverse(tilt));
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(flat.X, flat.Z)), tilt));
    }

    /// <summary>The turn that brings <paramref name="up"/> closer to <paramref name="wanted"/>, by no more than <paramref name="most"/> radians.</summary>
    /// <param name="side">What to turn over when they are opposite.</param>
    public static Quaternion Toward(Vector3 up, Vector3 wanted, Vector3 side, float most)
    {
        Vector3 axis = Vector3.Cross(up, wanted);
        float sine = axis.Length(), cosine = Vector3.Dot(up, wanted), angle = MathF.Atan2(sine, cosine);
        if (angle <= 1e-7f) return Quaternion.Identity;
        // Someone who walks on a planet turns by about 1e-5 in a frame. That is small too, but not opposite.
        return Quaternion.CreateFromAxisAngle(sine > 1e-5f || cosine > 0f ? axis / sine : side, MathF.Min(angle, most));
    }
}

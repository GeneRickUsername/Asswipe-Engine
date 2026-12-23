using System.Numerics;

namespace Asswipe.Client.Graphics;

/// <summary>The sides of what a view shows, to skip what lies outside of it.</summary>
public readonly struct ViewBounds
{
    private readonly Vector4 _left, _right, _bottom, _top, _near;

    /// <param name="viewProjection">View and projection, with depth reversed: 1 at the near plane.</param>
    public ViewBounds(in Matrix4x4 viewProjection)
    {
        var m = Matrix4x4.Transpose(viewProjection);
        Vector4 x = new(m.M11, m.M12, m.M13, m.M14), y = new(m.M21, m.M22, m.M23, m.M24), z = new(m.M31, m.M32, m.M33, m.M34), w = new(m.M41, m.M42, m.M43, m.M44);
        (_left, _right, _bottom, _top, _near) = (Side(w + x), Side(w - x), Side(w + y), Side(w - y), Side(w - z));
    }

    /// <summary>Whether any of a ball may be in view.</summary>
    public bool Shows(Vector3 middle, float radius)
    {
        var at = new Vector4(middle, 1f);
        return Vector4.Dot(_left, at) > -radius && Vector4.Dot(_right, at) > -radius && Vector4.Dot(_bottom, at) > -radius && Vector4.Dot(_top, at) > -radius && Vector4.Dot(_near, at) > -radius;
    }

    private static Vector4 Side(Vector4 plane) => plane / MathF.Max(new Vector3(plane.X, plane.Y, plane.Z).Length(), 1e-12f);
}

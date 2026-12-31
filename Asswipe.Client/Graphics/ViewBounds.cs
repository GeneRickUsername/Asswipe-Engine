using System.Numerics;
using System.Runtime.Intrinsics;

namespace Asswipe.Client.Graphics;

/// <summary>The sides of what a view shows, to skip what lies outside of it.</summary>
public readonly struct ViewBounds
{
    // Left, right, bottom and top, a column each, so that one multiplication gives how far inside of all four a point is.
    private readonly Matrix4x4 _sides;
    private readonly Plane _near;

    /// <param name="viewProjection">View and projection, with depth reversed: 1 at the near plane.</param>
    public ViewBounds(in Matrix4x4 viewProjection)
    {
        var m = Matrix4x4.Transpose(viewProjection);
        Vector4 x = new(m.M11, m.M12, m.M13, m.M14), y = new(m.M21, m.M22, m.M23, m.M24), z = new(m.M31, m.M32, m.M33, m.M34), w = new(m.M41, m.M42, m.M43, m.M44);
        Vector4 left = Side(w + x), right = Side(w - x), bottom = Side(w + y), top = Side(w - y);
        _sides = new Matrix4x4(left.X, right.X, bottom.X, top.X, left.Y, right.Y, bottom.Y, top.Y, left.Z, right.Z, bottom.Z, top.Z, left.W, right.W, bottom.W, top.W);
        _near = new Plane(Side(w - z));
    }

    /// <summary>Whether any of a ball may be in view.</summary>
    public bool Shows(Vector3 middle, float radius) =>
        Vector128.GreaterThanAll(Vector4.Transform(middle, _sides).AsVector128(), Vector128.Create(-radius)) && Plane.DotCoordinate(_near, middle) > -radius;

    private static Vector4 Side(Vector4 plane) => plane / MathF.Max(new Vector3(plane.X, plane.Y, plane.Z).Length(), 1e-12f);
}

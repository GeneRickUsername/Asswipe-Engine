using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// The surface of a ball as the six sides of a cube, so it can be cut into squares. A place on a side has x and y from -1 to 1.
/// Equal steps in x and y are nearly equal steps on the ground.
/// </summary>
public static class CubeSphere
{
    public const int Sides = 6;

    /// <summary>The middle of a side, and which way its x and y go. x cross y points out.</summary>
    public static (Vector3D<double> Out, Vector3D<double> X, Vector3D<double> Y) Axes(int side) => side switch
    {
        0 => (new(1, 0, 0), new(0, 0, -1), new(0, 1, 0)),
        1 => (new(-1, 0, 0), new(0, 0, 1), new(0, 1, 0)),
        2 => (new(0, 1, 0), new(1, 0, 0), new(0, 0, -1)),
        3 => (new(0, -1, 0), new(1, 0, 0), new(0, 0, 1)),
        4 => (new(0, 0, 1), new(1, 0, 0), new(0, 1, 0)),
        _ => (new(0, 0, -1), new(-1, 0, 0), new(0, 1, 0))
    };

    /// <summary>The way from the middle of the ball to a place on a side.</summary>
    public static Vector3D<double> Direction(int side, double x, double y)
    {
        var (outward, right, up) = Axes(side);
        return Vector3D.Normalize(outward + right * Math.Tan(x * (Math.PI / 4)) + up * Math.Tan(y * (Math.PI / 4)));
    }

    /// <summary>Which side a direction goes through, and where.</summary>
    public static (int Side, double X, double Y) Place(in Vector3D<double> direction)
    {
        double x = Math.Abs(direction.X), y = Math.Abs(direction.Y), z = Math.Abs(direction.Z);
        int side = x >= y && x >= z ? direction.X >= 0 ? 0 : 1 : y >= z ? direction.Y >= 0 ? 2 : 3 : direction.Z >= 0 ? 4 : 5;
        var (outward, right, up) = Axes(side);
        double depth = Vector3D.Dot(direction, outward);
        return (side, Math.Atan(Vector3D.Dot(direction, right) / depth) * (4 / Math.PI), Math.Atan(Vector3D.Dot(direction, up) / depth) * (4 / Math.PI));
    }
}

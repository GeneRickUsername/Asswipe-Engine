using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// A place, as floats from the middle of the cube of the world (the patch) it is in. The patches are counted in whole numbers and
/// lie beside and above each other, so it is as fine high over a planet and far round it as in the middle of the world.
/// </summary>
public struct PatchPlace
{
    /// <summary>How wide a patch is (m). An offset is good to a hundredth of a millimetre at its edge. Saved and sent places rely on it.</summary>
    public const double Width = 256.0;

    /// <summary>From the middle of the patch (m).</summary>
    public Vector3 Offset;
    /// <summary>Which patch, counted from the one in the middle of the world. Y counts up.</summary>
    public int X, Y, Z;

    public readonly Vector3D<double> World => new(X * Width + Offset.X, Y * Width + Offset.Y, Z * Width + Offset.Z);

    public static PatchPlace Of(in Vector3D<double> world)
    {
        PatchPlace place = default;
        (place.X, place.Offset.X) = Split(world.X);
        (place.Y, place.Offset.Y) = Split(world.Y);
        (place.Z, place.Offset.Z) = Split(world.Z);
        return place;
    }

    /// <summary>How far this is from another place, without ever counting from the middle of the world.</summary>
    public readonly Vector3 From(in PatchPlace other) => new(
        (float)(((long)X - other.X) * Width + ((double)Offset.X - other.Offset.X)),
        (float)(((long)Y - other.Y) * Width + ((double)Offset.Y - other.Offset.Y)),
        (float)(((long)Z - other.Z) * Width + ((double)Offset.Z - other.Offset.Z)));

    private static (int Patch, float Offset) Split(double at)
    {
        double patch = Math.Round(at / Width);
        if (!(Math.Abs(patch) < int.MaxValue)) return (0, (float)at); // not a number, or further than any place is
        return ((int)patch, (float)(at - patch * Width));
    }
}

/// <summary>A turn, stretch and place, as floats. See <see cref="PatchPlace"/>.</summary>
public struct PatchMatrix
{
    public Vector3 Right, Up, Forward;
    public PatchPlace Place;

    public readonly Matrix4X4<double> World
    {
        get
        {
            var at = Place.World;
            return new Matrix4X4<double>(
                Right.X, Right.Y, Right.Z, 0.0,
                Up.X, Up.Y, Up.Z, 0.0,
                Forward.X, Forward.Y, Forward.Z, 0.0,
                at.X, at.Y, at.Z, 1.0);
        }
    }

    public static PatchMatrix Of(in Matrix4X4<double> world) => new()
    {
        Right = new Vector3((float)world.M11, (float)world.M12, (float)world.M13),
        Up = new Vector3((float)world.M21, (float)world.M22, (float)world.M23),
        Forward = new Vector3((float)world.M31, (float)world.M32, (float)world.M33),
        Place = PatchPlace.Of(new Vector3D<double>(world.M41, world.M42, world.M43)),
    };
}

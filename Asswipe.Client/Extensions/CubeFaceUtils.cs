using System.Numerics;

using Silk.NET.Maths;

namespace Asswipe.Client.Extensions;

public enum CubeFace { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ }

public static class CubeFaceUtils
{
    public static (Vector3 Normal, Vector3 Up, Vector3 Right) GetFaceVectors(CubeFace face) => face switch
    {
        CubeFace.PositiveZ => ( Vector3.UnitZ,  Vector3.UnitY,  Vector3.UnitX),
        CubeFace.NegativeZ => (-Vector3.UnitZ,  Vector3.UnitY, -Vector3.UnitX),
        CubeFace.PositiveX => ( Vector3.UnitX,  Vector3.UnitY, -Vector3.UnitZ),
        CubeFace.NegativeX => (-Vector3.UnitX,  Vector3.UnitY,  Vector3.UnitZ),
        CubeFace.PositiveY => ( Vector3.UnitY, -Vector3.UnitZ,  Vector3.UnitX),
        CubeFace.NegativeY => (-Vector3.UnitY,  Vector3.UnitZ,  Vector3.UnitX),
        _ => throw new ArgumentOutOfRangeException(nameof(face))
    };

    public static Vector3 CubeToSphere(Vector3 pointOnCube)
    {
        // Normalize the vector so math treats it as a point on the surface of a unit cube
        // (Ensures coordinates are strictly within range -1 to 1)
        float x2 = pointOnCube.X * pointOnCube.X;
        float y2 = pointOnCube.Y * pointOnCube.Y;
        float z2 = pointOnCube.Z * pointOnCube.Z;

        return new Vector3(
            pointOnCube.X * MathF.Sqrt(1.0f - (y2 * 0.5f) - (z2 * 0.5f) + (y2 * z2 / 3.0f)),
            pointOnCube.Y * MathF.Sqrt(1.0f - (x2 * 0.5f) - (z2 * 0.5f) + (x2 * z2 / 3.0f)),
            pointOnCube.Z * MathF.Sqrt(1.0f - (x2 * 0.5f) - (y2 * 0.5f) + (x2 * y2 / 3.0f))
        );
    }

    public static Vector3 MapFaceToUnitCube(CubeFace face, Vector2 pos)
    {
        var (normal, up, right) = GetFaceVectors(face);
        return normal + (right * pos.X) + (up * pos.Y);
    }

    public static (Vector3D<double> Normal, Vector3D<double> Up, Vector3D<double> Right) GetFaceVectorsD(CubeFace face) => face switch
    {
        CubeFace.PositiveZ => (new Vector3D<double>(0, 0, 1), new Vector3D<double>(0, 1, 0), new Vector3D<double>(1, 0, 0)),
        CubeFace.NegativeZ => (new Vector3D<double>(0, 0, -1), new Vector3D<double>(0, 1, 0), new Vector3D<double>(-1, 0, 0)),
        CubeFace.PositiveX => (new Vector3D<double>(1, 0, 0), new Vector3D<double>(0, 1, 0), new Vector3D<double>(0, 0, -1)),
        CubeFace.NegativeX => (new Vector3D<double>(-1, 0, 0), new Vector3D<double>(0, 1, 0), new Vector3D<double>(0, 0, 1)),
        CubeFace.PositiveY => (new Vector3D<double>(0, 1, 0), new Vector3D<double>(0, 0, -1), new Vector3D<double>(1, 0, 0)),
        CubeFace.NegativeY => (new Vector3D<double>(0, -1, 0), new Vector3D<double>(0, 0, 1), new Vector3D<double>(1, 0, 0)),
        _ => throw new ArgumentOutOfRangeException(nameof(face))
    };

    public static Vector3D<double> CubeToSphereD(Vector3D<double> p)
    {
        double x2 = p.X * p.X;
        double y2 = p.Y * p.Y;
        double z2 = p.Z * p.Z;

        return new Vector3D<double>(
            p.X * Math.Sqrt(1.0 - (y2 * 0.5) - (z2 * 0.5) + (y2 * z2 / 3.0)),
            p.Y * Math.Sqrt(1.0 - (x2 * 0.5) - (z2 * 0.5) + (x2 * z2 / 3.0)),
            p.Z * Math.Sqrt(1.0 - (x2 * 0.5) - (y2 * 0.5) + (x2 * y2 / 3.0))
        );
    }

    public static Vector3D<double> MapFaceToUnitCubeD(CubeFace face, Vector2 pos)
    {
        var (normal, up, right) = GetFaceVectorsD(face);
        return normal + (right * pos.X) + (up * pos.Y);
    }

}

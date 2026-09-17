using System.Numerics;

namespace Asswipe.Engine.Extensions;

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
}
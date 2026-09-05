using System.Numerics;

namespace Asswipe.Engine.Extensions;

public enum CubeFace { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ }

public static class CubeFaceUtils
{
    public static (Vector3 Normal, Vector3 Up, Vector3 Right) GetFaceVectors(CubeFace face) => face switch
    {
        CubeFace.PositiveZ => (Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
        CubeFace.NegativeZ => (-Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX),
        CubeFace.PositiveX => (Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
        CubeFace.NegativeX => (-Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
        CubeFace.PositiveY => (Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitX),
        CubeFace.NegativeY => (-Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX),
        _ => throw new ArgumentOutOfRangeException(nameof(face))
    };

    public static Vector3 CubeToSphere(Vector3 pointOnCube)
    {
        float x2 = pointOnCube.X * pointOnCube.X;
        float y2 = pointOnCube.Y * pointOnCube.Y;
        float z2 = pointOnCube.Z * pointOnCube.Z;

        return new Vector3(
            pointOnCube.X * MathF.Sqrt(1.0f - y2 / 2.0f - z2 / 2.0f + y2 * z2 / 3.0f),
            pointOnCube.Y * MathF.Sqrt(1.0f - x2 / 2.0f - z2 / 2.0f + x2 * z2 / 3.0f),
            pointOnCube.Z * MathF.Sqrt(1.0f - x2 / 2.0f - y2 / 2.0f + x2 * y2 / 3.0f)
        );
    }

    public static Vector3 MapFaceToUnitCube(CubeFace face, Vector2 pos)
    {
        return face switch
        {
            CubeFace.PositiveX => new Vector3(1.0f, pos.Y, -pos.X),
            CubeFace.NegativeX => new Vector3(-1.0f, pos.Y, pos.X),
            CubeFace.PositiveY => new Vector3(pos.X, 1.0f, -pos.Y),
            CubeFace.NegativeY => new Vector3(pos.X, -1.0f, pos.Y),
            CubeFace.PositiveZ => new Vector3(pos.X, pos.Y, 1.0f),
            CubeFace.NegativeZ => new Vector3(-pos.X, pos.Y, -1.0f),
            _ => Vector3.Zero
        };
    }
}
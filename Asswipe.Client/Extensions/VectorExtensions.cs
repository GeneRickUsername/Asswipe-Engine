using System.Numerics;

using Silk.NET.Maths;

namespace Asswipe.Client.Extensions;

public static class VectorExtensions
{
    // --- Vector Conversions ---
    public static Vector3D<double> ToDouble(this Vector3 v) => new(v.X, v.Y, v.Z);
    public static Vector3 ToFloat(this Vector3D<double> v) => new((float)v.X, (float)v.Y, (float)v.Z);

    // --- Quaternion Conversions ---
    public static Quaternion<double> ToDouble(this Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    public static Quaternion ToFloat(this Quaternion<double> q) => new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);

    // --- Matrix Conversions ---

    /// <summary>
    /// Extension method to mimic System.Numerics Matrix4x4.Translation on Silk.NET Matrix4X4.
    /// </summary>
    public static Vector3D<double> GetTranslation(this Matrix4X4<double> matrix) => new(matrix.M41, matrix.M42, matrix.M43);

    /// <summary>
    /// Casts a double-precision Silk.NET Matrix4X4 to a System.Numerics float Matrix4x4.
    /// </summary>
    public static Matrix4x4 ToFloat(this Matrix4X4<double> m)
    {
        return new Matrix4x4(
            (float)m.M11, (float)m.M12, (float)m.M13, (float)m.M14,
            (float)m.M21, (float)m.M22, (float)m.M23, (float)m.M24,
            (float)m.M31, (float)m.M32, (float)m.M33, (float)m.M34,
            (float)m.M41, (float)m.M42, (float)m.M43, (float)m.M44
        );
    }

    /// <summary>
    /// Converts a world matrix in double precision to a float matrix relative to a double camera origin.
    /// Eliminates precision loss/jitter on the GPU.
    /// </summary>
    public static Matrix4x4 ToCameraRelativeFloat(this Matrix4X4<double> worldMatrix, Vector3D<double> cameraPos)
    {
        Vector3D<double> relativePos = worldMatrix.GetTranslation() - cameraPos;

        return new Matrix4x4(
            (float)worldMatrix.M11, (float)worldMatrix.M12, (float)worldMatrix.M13, (float)worldMatrix.M14,
            (float)worldMatrix.M21, (float)worldMatrix.M22, (float)worldMatrix.M23, (float)worldMatrix.M24,
            (float)worldMatrix.M31, (float)worldMatrix.M32, (float)worldMatrix.M33, (float)worldMatrix.M34,
            (float)relativePos.X, (float)relativePos.Y, (float)relativePos.Z, (float)worldMatrix.M44
        );
    }
}

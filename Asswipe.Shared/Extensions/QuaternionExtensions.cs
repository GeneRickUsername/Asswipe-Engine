using System.Numerics;

public static class QuaternionExtensions
{
    public static Quaternion CreateFromTwoVectors(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);

        float dot = Vector3.Dot(from, to);

        // 1. Parallel / Same direction (0 degree rotation)
        if (dot >= 0.999999f)
        {
            return Quaternion.Identity;
        }

        // 2. Opposite direction (180 degree rotation around any orthogonal axis)
        if (dot <= -0.999999f)
        {
            Vector3 orthogonal = Vector3.Cross(from, Vector3.UnitX);
            if (orthogonal.LengthSquared() < 0.000001f)
            {
                orthogonal = Vector3.Cross(from, Vector3.UnitY);
            }
            orthogonal = Vector3.Normalize(orthogonal);
            return Quaternion.CreateFromAxisAngle(orthogonal, MathF.PI);
        }

        // 3. General case: Half-angle quaternion formula
        Vector3 cross = Vector3.Cross(from, to);
        float w = MathF.Sqrt((1.0f + dot) * 2.0f);
        float invW = 1.0f / w;

        return new Quaternion(
            cross.X * invW,
            cross.Y * invW,
            cross.Z * invW,
            w * 0.5f
        );
    }

    /// <summary>
    /// Decomposes a Quaternion back into intrinsic ZYX Euler angles (Pitch=X, Yaw=Y, Roll=Z) in radians.
    /// Inverse of Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll).
    /// </summary>
    public static Vector3 ToEulerZYX(Quaternion q)
    {
        q = Quaternion.Normalize(q);

        // Pitch (X-axis rotation)
        float sinp = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinp) >= 1f
            ? MathF.CopySign(MathF.PI / 2f, sinp) // Gimbal lock clamp at +/- 90 deg
            : MathF.Asin(sinp);

        // Yaw (Y-axis rotation)
        float siny_cosp = 2f * (q.W * q.Y + q.X * q.Z);
        float cosy_cosp = 1f - 2f * (q.X * q.X + q.Y * q.Y);
        float yaw = MathF.Atan2(siny_cosp, cosy_cosp);

        // Roll (Z-axis rotation)
        float sinr_cosp = 2f * (q.W * q.Z + q.X * q.Y);
        float cosr_cosp = 1f - 2f * (q.Y * q.Y + q.Z * q.Z);
        float roll = MathF.Atan2(sinr_cosp, cosr_cosp);

        return new Vector3(pitch, yaw, roll);
    }
}

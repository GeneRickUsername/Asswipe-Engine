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
    /// Decomposes a Quaternion back into Euler angles (Pitch=X, Yaw=Y, Roll=Z) in radians: the exact inverse of
    /// <see cref="Quaternion.CreateFromYawPitchRoll"/> (roll about Z first, then pitch about X, then yaw about Y).
    /// At pitch = +/-90 deg (gimbal lock) yaw and roll are not separable, so the whole turn goes into yaw (roll = 0);
    /// the rebuilt rotation is still the same one, so editing through Euler values never snaps or flips there.
    /// </summary>
    public static Vector3 ToEulerZYX(Quaternion q)
    {
        q = Quaternion.Normalize(q);

        // Pitch (X-axis rotation): the Y component of the rotated Z axis is -sin(pitch) = 2(wx - yz).
        float sinp = 2f * (q.W * q.X - q.Y * q.Z);
        if (sinp >= 0.999999f || sinp <= -0.999999f)
        {
            float sign = MathF.Sign(sinp);
            // Locked: yaw and roll turn the same axis, fold them together into yaw.
            float lockedYaw = 2f * MathF.Atan2(q.Y, q.W);
            return new Vector3(sign * MathF.PI / 2f, lockedYaw, 0f);
        }
        float pitch = MathF.Asin(sinp);

        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll);
    }
}

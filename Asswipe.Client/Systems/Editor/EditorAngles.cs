using System.Numerics;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A rotation as the angles the editors' number fields show and take: pitch (X), yaw (Y) and roll (Z) in degrees.</summary>
public static class EditorAngles
{
    private const float ToDegrees = 180f / MathF.PI;

    public static Vector3 Of(Quaternion q)
    {
        q = q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
        float sin = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sin) >= 1f ? MathF.CopySign(MathF.PI / 2f, sin) : MathF.Asin(sin);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * ToDegrees;
    }

    /// <summary><paramref name="q"/> with one of its angles (0 pitch, 1 yaw, 2 roll) set.</summary>
    public static Quaternion With(Quaternion q, int axis, float degrees)
    {
        var angles = Of(q);
        angles[axis] = degrees;
        angles /= ToDegrees;
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z));
    }
}

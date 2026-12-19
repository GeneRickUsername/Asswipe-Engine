using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public static class MapMath
{
    private const float Deg2Rad = MathF.PI / 180f;

    /// <summary>Euler degrees [pitch, yaw, roll] to a rotation, matching QuaternionYamlConverter.</summary>
    public static Quaternion Euler(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(degrees.Y * Deg2Rad, degrees.X * Deg2Rad, degrees.Z * Deg2Rad);

    public static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * Deg2Rad);

    /// <summary>Ray against an oriented box; returns the entry distance and the face normal (world).</summary>
    public static bool RayBox(Vector3 origin, Vector3 dir, Vector3 center, Quaternion rotation, Vector3 halfExtents, float maxDistance, out float distance, out Vector3 normal)
    {
        distance = 0f;
        normal = Vector3.Zero;
        Quaternion inv = Quaternion.Inverse(rotation);
        Vector3 o = Vector3.Transform(origin - center, inv);
        Vector3 d = Vector3.Transform(dir, inv);

        float tMin = 0f, tMax = maxDistance;
        int axis = -1;
        float sign = 0f;
        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z;
            float di = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
            float hi = i == 0 ? halfExtents.X : i == 1 ? halfExtents.Y : halfExtents.Z;
            if (MathF.Abs(di) < 1e-8f)
            {
                if (oi < -hi || oi > hi) return false;
                continue;
            }
            float t1 = (-hi - oi) / di, t2 = (hi - oi) / di;
            float s = -1f;
            if (t1 > t2) { (t1, t2) = (t2, t1); s = 1f; }
            if (t1 > tMin) { tMin = t1; axis = i; sign = s; }
            if (t2 < tMax) tMax = t2;
            if (tMin > tMax) return false;
        }

        if (axis < 0) return false; // origin inside the box
        Vector3 local = axis == 0 ? new Vector3(sign, 0, 0) : axis == 1 ? new Vector3(0, sign, 0) : new Vector3(0, 0, sign);
        normal = Vector3.Transform(local, rotation);
        distance = tMin;
        return true;
    }
}


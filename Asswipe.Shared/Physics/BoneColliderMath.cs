using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>World placement of one bone collider: centre (double, planet scale) and orientation (no scale).</summary>
public readonly record struct ColliderPose(Vector3D<double> Center, Quaternion Rotation);

/// <summary>Result of an analytic ray/sweep test against a bone collider.</summary>
public struct ColliderHit
{
    /// <summary>Distance along the (normalised) ray.</summary>
    public float Distance;
    public Vector3D<double> Point;
    /// <summary>Outward surface normal at the hit (world).</summary>
    public Vector3 Normal;
}

/// <summary>
/// Pure geometry for <see cref="BoneColliderDefinition"/>s: placing a collider on an animated bone and testing rays or swept
/// spheres against it without any physics bodies. Shared by hit detection (server or client), the damage model and the
/// Skeleton Collider Editor; BepuPhysicsSystem uses <see cref="GetWorldPose"/> to place ragdoll bodies.
/// Everything is computed relative to the ray origin in float, so it stays precise far from the world origin.
/// </summary>
public static class BoneColliderMath
{
    /// <summary>Rotation part of a (possibly scaled) row-vector world matrix.</summary>
    public static Quaternion ExtractRotation(in Matrix4X4<double> m)
    {
        var x = new Vector3((float)m.M11, (float)m.M12, (float)m.M13);
        var y = new Vector3((float)m.M21, (float)m.M22, (float)m.M23);
        var z = new Vector3((float)m.M31, (float)m.M32, (float)m.M33);
        float lx = x.Length(), ly = y.Length(), lz = z.Length();
        if (lx < 1e-12f || ly < 1e-12f || lz < 1e-12f) return Quaternion.Identity;
        x /= lx; y /= ly; z /= lz;
        var rot = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        var q = Quaternion.CreateFromRotationMatrix(rot);
        return q.LengthSquared() > 1e-12f && float.IsFinite(q.W) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    /// <summary>Collider pose for a bone whose world matrix is <paramref name="boneWorld"/>.</summary>
    public static ColliderPose GetWorldPose(in Matrix4X4<double> boneWorld, BoneColliderDefinition def)
    {
        Quaternion boneRot = ExtractRotation(boneWorld);
        return GetWorldPose(boneWorld.GetTranslation(), boneRot, def);
    }

    public static ColliderPose GetWorldPose(Vector3D<double> boneHead, Quaternion boneRotation, BoneColliderDefinition def)
    {
        Quaternion local = def.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(def.Rotation) : Quaternion.Identity;
        Vector3D<double> center = boneHead + Vector3.Transform(def.Offset, boneRotation).ToDouble();
        return new ColliderPose(center, Quaternion.Normalize(Quaternion.Concatenate(local, boneRotation)));
    }

    /// <summary>Inverse of <see cref="GetWorldPose(Vector3D{double}, Quaternion, BoneColliderDefinition)"/>: the bone head and rotation for a body pose.</summary>
    public static void BoneFromColliderPose(in ColliderPose pose, BoneColliderDefinition def, out Vector3D<double> boneHead, out Quaternion boneRotation)
    {
        Quaternion local = def.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(def.Rotation) : Quaternion.Identity;
        boneRotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(local), pose.Rotation));
        boneHead = pose.Center - Vector3.Transform(def.Offset, boneRotation).ToDouble();
    }

    public static float ScaledRadius(BoneColliderDefinition def) =>
        MathF.Max(0.001f, def.Radius * MathF.Max(0.001f, 0.5f * (MathF.Abs(def.Scale.X) + MathF.Abs(def.Scale.Z))));

    public static float ScaledLength(BoneColliderDefinition def) => MathF.Max(0f, def.Length * MathF.Abs(def.Scale.Y));

    public static Vector3 ScaledSize(BoneColliderDefinition def) =>
        Vector3.Max(new Vector3(0.002f), def.Size * Vector3.Abs(def.Scale));

    /// <summary>Volume in m^3 (used to split mass when fractions are missing and by the editor readout).</summary>
    public static float Volume(BoneColliderDefinition def)
    {
        float r = ScaledRadius(def), l = ScaledLength(def);
        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere: return 4f / 3f * MathF.PI * r * r * r;
            case ColliderShapeKind.Box: { var s = ScaledSize(def); return s.X * s.Y * s.Z; }
            case ColliderShapeKind.Cylinder: return MathF.PI * r * r * l;
            default: return MathF.PI * r * r * l + 4f / 3f * MathF.PI * r * r * r;
        }
    }

    /// <summary>
    /// Ray (or sphere of <paramref name="sweepRadius"/> moving along the ray) against a collider. <paramref name="direction"/> must be
    /// normalised. Returns false on a miss or when the hit is beyond <paramref name="maxDistance"/>.
    /// </summary>
    public static bool Raycast(BoneColliderDefinition def, in ColliderPose pose, Vector3D<double> origin, Vector3 direction,
        float maxDistance, out ColliderHit hit, float sweepRadius = 0f)
    {
        hit = default;
        Quaternion inv = Quaternion.Inverse(pose.Rotation);
        Vector3 o = Vector3.Transform((origin - pose.Center).ToFloat(), inv);
        Vector3 d = Vector3.Transform(direction, inv);
        float r = ScaledRadius(def) + sweepRadius;
        float t;
        Vector3 nLocal;

        bool found = def.Shape switch
        {
            ColliderShapeKind.Sphere => RaySphere(o, d, Vector3.Zero, r, out t, out nLocal),
            ColliderShapeKind.Box => RayBox(o, d, ScaledSize(def) * 0.5f + new Vector3(sweepRadius), out t, out nLocal),
            ColliderShapeKind.Cylinder => RayCylinder(o, d, r, ScaledLength(def) * 0.5f + sweepRadius, out t, out nLocal),
            _ => RayCapsule(o, d, ScaledLength(def) * 0.5f, r, out t, out nLocal)
        };

        if (!found || t > maxDistance) return false;

        hit.Distance = MathF.Max(0f, t);
        hit.Point = origin + (direction * hit.Distance).ToDouble();
        hit.Normal = Vector3.Normalize(Vector3.Transform(nLocal, pose.Rotation));
        return true;
    }

    /// <summary>True when <paramref name="point"/> is inside the collider (inflated by <paramref name="margin"/>).</summary>
    public static bool Contains(BoneColliderDefinition def, in ColliderPose pose, Vector3D<double> point, float margin = 0f)
    {
        Vector3 p = Vector3.Transform((point - pose.Center).ToFloat(), Quaternion.Inverse(pose.Rotation));
        float r = ScaledRadius(def) + margin;
        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere: return p.LengthSquared() <= r * r;
            case ColliderShapeKind.Box:
            {
                var h = ScaledSize(def) * 0.5f + new Vector3(margin);
                return MathF.Abs(p.X) <= h.X && MathF.Abs(p.Y) <= h.Y && MathF.Abs(p.Z) <= h.Z;
            }
            case ColliderShapeKind.Cylinder:
                return MathF.Abs(p.Y) <= ScaledLength(def) * 0.5f + margin && p.X * p.X + p.Z * p.Z <= r * r;
            default:
            {
                float h = ScaledLength(def) * 0.5f;
                var c = new Vector3(0f, Math.Clamp(p.Y, -h, h), 0f);
                return Vector3.DistanceSquared(p, c) <= r * r;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Local-space primitives (shape centred at the origin, axis +Y)
    // ------------------------------------------------------------------------------------------------------------

    public static bool RaySphere(Vector3 o, Vector3 d, Vector3 c, float r, out float t, out Vector3 n)
    {
        t = 0f; n = Vector3.UnitY;
        Vector3 m = o - c;
        float b = Vector3.Dot(m, d);
        float cc = Vector3.Dot(m, m) - r * r;
        if (cc <= 0f) { t = 0f; n = m.LengthSquared() > 1e-12f ? Vector3.Normalize(m) : -d; return true; } // starts inside
        if (b > 0f) return false;
        float disc = b * b - cc;
        if (disc < 0f) return false;
        t = -b - MathF.Sqrt(disc);
        n = Vector3.Normalize(m + d * t);
        return true;
    }

    public static bool RayCapsule(Vector3 o, Vector3 d, float halfLength, float r, out float t, out Vector3 n)
    {
        t = float.MaxValue; n = Vector3.UnitY;
        bool any = false;

        // Infinite cylinder about Y, clipped to the segment.
        float a = d.X * d.X + d.Z * d.Z;
        if (a > 1e-10f)
        {
            float b = o.X * d.X + o.Z * d.Z;
            float c = o.X * o.X + o.Z * o.Z - r * r;
            float disc = b * b - a * c;
            if (disc >= 0f)
            {
                float tc = (-b - MathF.Sqrt(disc)) / a;
                if (c <= 0f) tc = 0f; // inside the infinite cylinder already
                float y = o.Y + d.Y * tc;
                if (tc >= 0f && y >= -halfLength && y <= halfLength)
                {
                    t = tc;
                    var p = o + d * tc;
                    n = c <= 0f ? -d : Vector3.Normalize(new Vector3(p.X, 0f, p.Z));
                    any = true;
                }
            }
        }

        if (RaySphere(o, d, new Vector3(0f, halfLength, 0f), r, out float t1, out var n1) && t1 < t) { t = t1; n = n1; any = true; }
        if (RaySphere(o, d, new Vector3(0f, -halfLength, 0f), r, out float t2, out var n2) && t2 < t) { t = t2; n = n2; any = true; }
        return any;
    }

    public static bool RayBox(Vector3 o, Vector3 d, Vector3 half, out float t, out Vector3 n)
    {
        t = 0f; n = Vector3.UnitY;
        float tMin = float.NegativeInfinity, tMax = float.PositiveInfinity;
        int axisMin = 1; float signMin = 1f;

        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z;
            float di = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
            float hi = i == 0 ? half.X : i == 1 ? half.Y : half.Z;
            if (MathF.Abs(di) < 1e-9f)
            {
                if (oi < -hi || oi > hi) return false;
                continue;
            }
            float inv = 1f / di;
            float t0 = (-hi - oi) * inv, t1 = (hi - oi) * inv;
            float sign = -1f;
            if (t0 > t1) { (t0, t1) = (t1, t0); sign = 1f; }
            if (t0 > tMin) { tMin = t0; axisMin = i; signMin = sign; }
            tMax = MathF.Min(tMax, t1);
            if (tMin > tMax) return false;
        }

        if (tMax < 0f) return false;
        bool inside = tMin < 0f;
        t = inside ? 0f : tMin;
        n = inside ? -d : axisMin == 0 ? new Vector3(signMin, 0, 0) : axisMin == 1 ? new Vector3(0, signMin, 0) : new Vector3(0, 0, signMin);
        return true;
    }

    public static bool RayCylinder(Vector3 o, Vector3 d, float r, float halfLength, out float t, out Vector3 n)
    {
        t = float.MaxValue; n = Vector3.UnitY;
        bool any = false;

        if (MathF.Abs(o.Y) <= halfLength && o.X * o.X + o.Z * o.Z <= r * r) { t = 0f; n = -d; return true; }

        float a = d.X * d.X + d.Z * d.Z;
        if (a > 1e-10f)
        {
            float b = o.X * d.X + o.Z * d.Z;
            float c = o.X * o.X + o.Z * o.Z - r * r;
            float disc = b * b - a * c;
            if (disc >= 0f)
            {
                float tc = (-b - MathF.Sqrt(disc)) / a;
                float y = o.Y + d.Y * tc;
                if (tc >= 0f && MathF.Abs(y) <= halfLength)
                {
                    t = tc;
                    var p = o + d * tc;
                    n = Vector3.Normalize(new Vector3(p.X, 0f, p.Z));
                    any = true;
                }
            }
        }

        if (MathF.Abs(d.Y) > 1e-9f)
        {
            foreach (float cap in stackalloc float[] { halfLength, -halfLength })
            {
                float tc = (cap - o.Y) / d.Y;
                if (tc < 0f || tc >= t) continue;
                var p = o + d * tc;
                if (p.X * p.X + p.Z * p.Z > r * r) continue;
                t = tc;
                n = new Vector3(0f, MathF.Sign(cap), 0f);
                any = true;
            }
        }

        return any;
    }
}

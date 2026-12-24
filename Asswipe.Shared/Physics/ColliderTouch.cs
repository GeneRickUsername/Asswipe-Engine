using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>Where two <see cref="BoneColliderDefinition"/>s touch, without any physics bodies.</summary>
public static class ColliderTouch
{
    private const int Steps = 12;

    /// <summary>
    /// Adds the places (at most three) where <paramref name="a"/> comes within <paramref name="gap"/> of <paramref name="b"/>:
    /// where they are nearest, and at the ends of a long one that lies along the other. Places closer together than
    /// <paramref name="apart"/> count as one.
    /// </summary>
    public static void Collect(BoneColliderDefinition a, in ColliderPose poseA, BoneColliderDefinition b, in ColliderPose poseB, float gap, float apart, List<(Vector3D<double> At, float Gap)> into)
    {
        // Everything around a's middle, so it stays precise far out.
        Quaternion toA = Quaternion.Inverse(poseA.Rotation), toB = Quaternion.Inverse(poseB.Rotation);
        Vector3 middleB = (poseB.Center - poseA.Center).ToFloat();
        int first = into.Count;
        float half = a.Shape is ColliderShapeKind.Sphere or ColliderShapeKind.Box ? 0f : BoneColliderMath.ScaledLength(a) * 0.5f;
        for (int k = 0; k < (half > 0f ? 3 : 1); k++)
        {
            Vector3 p = k == 0 ? Vector3.Zero : Vector3.Transform(new Vector3(0f, k == 1 ? half : -half, 0f), poseA.Rotation), q = p;
            float ra = 0f, rb = 0f;
            for (int i = 0; i < (k == 0 ? Steps : 1); i++)
            {
                q = middleB + Vector3.Transform(Core(b, Vector3.Transform(p - middleB, toB), out rb), poseB.Rotation);
                p = Vector3.Transform(Core(a, Vector3.Transform(k == 0 ? q : p, toA), out ra), poseA.Rotation);
            }
            Vector3 way = q - p;
            float distance = way.Length(), open = distance - ra - rb;
            if (open > gap) continue;
            var at = poseA.Center + (distance > 1e-6f ? p + way / distance * (ra + open * 0.5f) : p).ToDouble();
            bool known = false;
            for (int i = first; i < into.Count && !known; i++) known = (into[i].At - at).LengthSquared < apart * apart;
            if (!known) into.Add((at, open));
        }
    }

    /// <summary>The point nearest <paramref name="p"/> in what is left of a collider (in its own space) without its round skin, which is <paramref name="radius"/> thick.</summary>
    private static Vector3 Core(BoneColliderDefinition def, Vector3 p, out float radius)
    {
        radius = BoneColliderMath.ScaledRadius(def);
        float half = BoneColliderMath.ScaledLength(def) * 0.5f;
        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere: return Vector3.Zero;
            case ColliderShapeKind.Box:
                radius = 0f;
                var size = BoneColliderMath.ScaledSize(def) * 0.5f;
                return Vector3.Clamp(p, -size, size);
            case ColliderShapeKind.Cylinder:
                float away = MathF.Sqrt(p.X * p.X + p.Z * p.Z), share = away > radius ? radius / away : 1f;
                radius = 0f;
                return new Vector3(p.X * share, Math.Clamp(p.Y, -half, half), p.Z * share);
            default: return new Vector3(0f, Math.Clamp(p.Y, -half, half), 0f);
        }
    }
}

using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// The geometry of organs, which are ellipsoids: the damage code and the Creature Editor use the same, so what the editor
/// shows is what gets hit. A point in an organ's unit frame is inside it when it is nearer than 1 to the middle.
/// </summary>
public static class OrganShape
{
    /// <summary>The smallest half size (m) an organ can have.</summary>
    public const float Least = 0.005f;

    private const int SurfacePoints = 96;
    private static readonly Vector3[] Surface = Spread(SurfacePoints);

    /// <summary>A usable rotation: one that was never set is none.</summary>
    public static Quaternion Turn(Quaternion rotation) => rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rotation) : Quaternion.Identity;

    /// <summary>The world rotation of something turned by <paramref name="local"/> on a bone.</summary>
    public static Quaternion Concat(Quaternion local, Quaternion bone) => Quaternion.Normalize(Quaternion.Concatenate(Turn(local), bone));

    /// <summary>Where an organ is in the world, by the world matrix of its bone (whose scale doesn't count).</summary>
    public static ColliderPose Pose(OrganDefinition organ, in Matrix4X4<double> bone)
    {
        var rotation = BoneColliderMath.ExtractRotation(bone);
        return new ColliderPose(bone.GetTranslation() + Vector3.Transform(organ.Offset, rotation).ToDouble(), Concat(organ.Rotation, rotation));
    }

    /// <summary>Puts an organ where <paramref name="pose"/> is in the world, on a bone.</summary>
    public static void Place(OrganDefinition organ, in Matrix4X4<double> bone, in ColliderPose pose)
    {
        var inverse = Quaternion.Inverse(BoneColliderMath.ExtractRotation(bone));
        organ.Offset = Vector3.Transform((pose.Center - bone.GetTranslation()).ToFloat(), inverse);
        organ.Rotation = Concat(pose.Rotation, inverse);
    }

    /// <summary>A pose on the other side of a rig, whose left and right are along its X.</summary>
    public static ColliderPose Mirror(in ColliderPose pose, Vector3D<double> rigOrigin, Quaternion rigRotation)
    {
        var inverse = Quaternion.Inverse(rigRotation);
        var at = Vector3.Transform((pose.Center - rigOrigin).ToFloat(), inverse);
        var turn = Quaternion.Concatenate(pose.Rotation, inverse);
        at.X = -at.X;
        turn = new Quaternion(turn.X, -turn.Y, -turn.Z, turn.W);
        return new ColliderPose(rigOrigin + Vector3.Transform(at, rigRotation).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(turn, rigRotation)));
    }

    /// <summary>A world point in an organ's unit frame.</summary>
    public static Vector3 ToUnit(Vector3D<double> point, in ColliderPose pose, Vector3 halfExtents) =>
        Vector3.Transform((point - pose.Center).ToFloat(), Quaternion.Inverse(pose.Rotation)) / halfExtents;

    /// <summary>Whether a path goes through an organ. Both are in its unit frame.</summary>
    public static bool SegmentHits(Vector3 start, Vector3 delta)
    {
        if (start.LengthSquared() <= 1f) return true;
        float length = delta.LengthSquared();
        if (length < 1e-10f) return false;
        float t = Math.Clamp(-Vector3.Dot(start, delta) / length, 0f, 1f);
        return (start + delta * t).LengthSquared() <= 1f;
    }

    /// <summary>Whether a path of <paramref name="depth"/> metres goes through an organ in the world.</summary>
    public static bool PathHits(Vector3D<double> from, Vector3 direction, float depth, in ColliderPose pose, Vector3 halfExtents) =>
        SegmentHits(ToUnit(from, pose, halfExtents), Vector3.Transform(direction * depth, Quaternion.Inverse(pose.Rotation)) / halfExtents);

    /// <summary>Approximate distance (m) from a point in the unit frame to the organ. 0 inside.</summary>
    public static float Distance(Vector3 unit, Vector3 halfExtents) => unit.LengthSquared() <= 1f ? 0f : ToSurface(unit, halfExtents);

    /// <summary>Approximate depth (m) of a point in the unit frame below the organ's surface. 0 outside.</summary>
    public static float Depth(Vector3 unit, Vector3 halfExtents)
    {
        if (unit.LengthSquared() >= 1f) return 0f;
        return unit.LengthSquared() < 1e-8f ? MathF.Min(halfExtents.X, MathF.Min(halfExtents.Y, halfExtents.Z)) : ToSurface(unit, halfExtents);
    }

    private static float ToSurface(Vector3 unit, Vector3 halfExtents) => ((unit - unit / unit.Length()) * halfExtents).Length();

    /// <summary>About how deep (m) two organs are in each other. 0: they don't touch.</summary>
    public static float Overlap(in ColliderPose a, Vector3 halfA, in ColliderPose b, Vector3 halfB)
    {
        if ((a.Center - b.Center).Length > Largest(halfA) + Largest(halfB)) return 0f;
        return MathF.Max(Into(a, halfA, b, halfB), Into(b, halfB, a, halfA));
    }

    private static float Largest(Vector3 v) => MathF.Max(v.X, MathF.Max(v.Y, v.Z));

    /// <summary>The deepest that the surface of one gets into the other.</summary>
    private static float Into(in ColliderPose a, Vector3 halfA, in ColliderPose b, Vector3 halfB)
    {
        float deepest = 0f;
        foreach (var on in Surface)
            deepest = MathF.Max(deepest, Depth(ToUnit(a.Center + Vector3.Transform(on * halfA, a.Rotation).ToDouble(), b, halfB), halfB));
        return deepest;
    }

    /// <summary>Points spread evenly over a unit sphere.</summary>
    private static Vector3[] Spread(int count)
    {
        var points = new Vector3[count];
        float golden = MathF.PI * (3f - MathF.Sqrt(5f));
        for (int i = 0; i < count; i++)
        {
            float y = 1f - 2f * (i + 0.5f) / count, r = MathF.Sqrt(1f - y * y);
            points[i] = new Vector3(r * MathF.Cos(golden * i), y, r * MathF.Sin(golden * i));
        }
        return points;
    }
}

using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;

namespace Asswipe.Shared.Extensions;

/// <summary>
/// Blending on working-bone dictionaries (bone name -> local transform). All blends are "towards": the working value
/// moves towards the pose by <c>weight</c> (unclamped, so overshooting curves extrapolate along the shortest arc).
/// </summary>
public static class PoseMath
{
    public static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    public static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) => a + (b - a) * t;

    /// <summary>
    /// Interpolates or extrapolates rotation along the shortest arc without flipping.
    /// </summary>
    public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t)
    {
        a = Quaternion.Normalize(a);
        b = Quaternion.Normalize(b);

        if (t >= 0f && t <= 1f)
            return Quaternion.Slerp(a, b, t);

        // Clamp extreme overshoot so joints cannot hyper-extend past 1.35x delta angle
        t = Math.Clamp(t, -0.35f, 1.35f);

        Quaternion delta = b * Quaternion.Conjugate(a);
        if (delta.W < 0f)
            delta = new Quaternion(-delta.X, -delta.Y, -delta.Z, -delta.W);

        delta = Quaternion.Normalize(delta);
        float w = Math.Clamp(delta.W, -1f, 1f);
        float halfAngle = MathF.Acos(w);

        if (halfAngle < 1e-5f)
            return b;

        float sinHalf = MathF.Sin(halfAngle);
        Vector3 axis = new Vector3(delta.X, delta.Y, delta.Z) / sinHalf;

        Quaternion scaledDelta = Quaternion.CreateFromAxisAngle(axis, halfAngle * 2f * t);
        return Quaternion.Normalize(scaledDelta * a);
    }

    /// <summary>Blends a cached pose into the working bones. Only the channels the pose drives are touched.</summary>
    public static void BlendPoseIntoWorking(Dictionary<string, BonePoseSample> workingBones, CompiledPose? pose, float weight)
        => BlendPoseIntoWorking(workingBones, pose, weight, null);

    /// <summary>As above, only the bones <paramref name="mask"/> accepts (null = every bone the pose owns).</summary>
    public static void BlendPoseIntoWorking(Dictionary<string, BonePoseSample> workingBones, CompiledPose? pose, float weight, Func<string, bool>? mask)
    {
        if (pose == null || MathF.Abs(weight) < 0.0001f || !float.IsFinite(weight))
            return;

        var names = pose.BoneNames;
        for (int i = 0; i < names.Length; i++)
        {
            if (mask != null && !mask(names[i])) continue;
            if (!workingBones.TryGetValue(names[i], out var current))
                continue;

            float w = weight * pose.Weights[i];
            if (MathF.Abs(w) < 0.0001f) continue;

            workingBones[names[i]] = BlendSample(current, pose.Samples[i], pose.Channels[i], w);
        }
    }

    /// <summary>Blends every bone of <paramref name="source"/> that also exists in <paramref name="workingBones"/>.</summary>
    public static void BlendInto(Dictionary<string, BonePoseSample> workingBones, Dictionary<string, BonePoseSample> source, float weight)
    {
        if (MathF.Abs(weight) < 0.0001f || !float.IsFinite(weight))
            return;

        foreach (var (name, target) in source)
        {
            if (!workingBones.TryGetValue(name, out var current))
                continue;

            workingBones[name] = BlendSample(current, target, PoseChannels.All, weight);
        }
    }

    /// <summary>Overwrites <paramref name="destination"/> with <paramref name="source"/> without reallocating once warmed up.</summary>
    public static void CopyInto(Dictionary<string, BonePoseSample> destination, Dictionary<string, BonePoseSample> source)
    {
        destination.Clear();
        foreach (var (name, sample) in source) // struct enumerator: no allocation
            destination[name] = sample;
    }

    /// <inheritdoc cref="CopyInto(Dictionary{string, BonePoseSample}, Dictionary{string, BonePoseSample})"/>
    public static void CopyInto(Dictionary<string, BonePoseSample> destination, IReadOnlyDictionary<string, BonePoseSample> source)
    {
        destination.Clear();
        foreach (var (name, sample) in source)
            destination[name] = sample;
    }

    public static BonePoseSample BlendSample(in BonePoseSample current, in BonePoseSample target, PoseChannels channels, float weight)
    {
        BonePoseSample result = current;
        if ((channels & PoseChannels.Position) != 0)
            result.Position = LerpUnclamped(current.Position, target.Position, weight);
        if ((channels & PoseChannels.Rotation) != 0)
            result.Rotation = SlerpUnclamped(current.Rotation, target.Rotation, weight);
        if ((channels & PoseChannels.Scale) != 0)
            result.Scale = LerpUnclamped(current.Scale, target.Scale, weight);
        return result;
    }

    /// <summary>Weighted quaternion average (weights may be negative, e.g. spline bases), hemisphere-aligned to <paramref name="reference"/>.</summary>
    public static Quaternion WeightedRotation(Quaternion reference, ReadOnlySpan<Quaternion> rotations, ReadOnlySpan<float> weights)
    {
        Vector4 sum = Vector4.Zero;
        for (int i = 0; i < rotations.Length; i++)
        {
            Quaternion q = rotations[i];
            if (Quaternion.Dot(q, reference) < 0f) q = Quaternion.Negate(q);
            sum += new Vector4(q.X, q.Y, q.Z, q.W) * weights[i];
        }

        float lenSq = sum.LengthSquared();
        if (lenSq < 1e-12f || !float.IsFinite(lenSq))
            return reference;

        sum /= MathF.Sqrt(lenSq);
        return new Quaternion(sum.X, sum.Y, sum.Z, sum.W);
    }
}

using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Definitions.Animation;

namespace Asswipe.Shared.Extensions;

public static class PoseMath
{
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

    public static void BlendPoseIntoWorking(
        Dictionary<string, BonePoseSample> workingBones,
        PoseDefinition overlayPose,
        float weight)
    {
        if (MathF.Abs(weight) < 0.0001f)
            return;

        foreach (var target in overlayPose.Bones)
        {
            if (string.IsNullOrWhiteSpace(target.Item1.BoneName))
                continue;

            if (!workingBones.TryGetValue(target.Item1.BoneName, out var current))
                continue;

            current.Position = LerpUnclamped(current.Position, target.Item2.Position.ToFloat(), weight);
            current.Rotation = SlerpUnclamped(current.Rotation, target.Item2.Rotation, weight);
            current.Scale = LerpUnclamped(current.Scale, target.Item2.Scale, weight);
            workingBones[target.Item1.BoneName] = current;
        }
    }
}
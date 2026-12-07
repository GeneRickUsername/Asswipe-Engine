using System.Numerics;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Shared.Extensions;

/// <summary>A joint limit expressed in the solver's (world-aligned, chain-root-relative) frame.</summary>
public struct FabrikJointLimit
{
    public IKConstraintType Type;

    /// <summary>Cone: max deflection from the parent segment's direction, in radians.</summary>
    public float MaxConeRadians;

    /// <summary>Hinge: rotation axis in solver space (unit length).</summary>
    public Vector3 HingeAxis;
    public float MinHingeRadians;
    public float MaxHingeRadians;

    public static FabrikJointLimit From(in IKJointConstraintComponent c, Quaternion jointWorldRotation)
    {
        var limit = new FabrikJointLimit { Type = c.Type };
        const float degToRad = MathF.PI / 180f;

        switch (c.Type)
        {
            case IKConstraintType.Cone:
                limit.MaxConeRadians = MathF.Max(0f, c.MaxAngleDegrees) * degToRad;
                break;

            case IKConstraintType.Hinge:
                Vector3 axis = c.HingeAxis.LengthSquared() > 1e-10f ? Vector3.Normalize(c.HingeAxis) : Vector3.UnitX;
                axis = Vector3.Transform(axis, jointWorldRotation);
                limit.HingeAxis = axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) : Vector3.UnitX;

                float maxDeg = c.MaxHingeAngleDegrees != 0f ? c.MaxHingeAngleDegrees : c.MaxAngleDegrees;
                float minDeg = c.MinAngleDegrees;
                if (minDeg > maxDeg) (minDeg, maxDeg) = (maxDeg, minDeg);
                limit.MinHingeRadians = minDeg * degToRad;
                limit.MaxHingeRadians = maxDeg * degToRad;
                break;
        }

        return limit;
    }
}

/// <summary>
/// FABRIK (Aristidou &amp; Lasenby 2011) on a single chain of joint positions, index 0 = chain root (fixed),
/// N-1 = end effector. Pure math on spans so it can be exercised headless.
///
/// Positions should be expressed relative to the chain root (not absolute world coordinates) so single precision
/// stays accurate far from the origin. Joint limits are applied in the forward (root -> effector) pass only, where the
/// parent segment is already final; applying them in the backward pass would move joints the pass just placed.
/// </summary>
public static class FabrikSolver
{
    public const float Epsilon = 1e-6f;
    public const float EpsilonSq = 1e-12f;

    public enum Result { Skipped, Reached, Unreachable, MaxIterations }

    /// <summary>Segment lengths from current positions; returns total length (0 if the chain is degenerate).</summary>
    public static float MeasureLengths(ReadOnlySpan<Vector3> positions, Span<float> lengths)
    {
        float total = 0f;
        for (int i = 0; i < positions.Length - 1; i++)
        {
            float d = Vector3.Distance(positions[i], positions[i + 1]);
            lengths[i] = float.IsFinite(d) ? d : 0f;
            total += lengths[i];
        }
        return total;
    }

    /// <param name="positions">Joint positions, solved in place.</param>
    /// <param name="lengths">Segment lengths (positions.Length - 1).</param>
    /// <param name="limits">Optional per-joint limits (same length as positions); limit[i] constrains segment i -> i+1 against segment i-1 -> i.</param>
    public static Result Solve(
        Span<Vector3> positions,
        ReadOnlySpan<float> lengths,
        Vector3 target,
        int iterations,
        float tolerance,
        ReadOnlySpan<FabrikJointLimit> limits = default)
    {
        int n = positions.Length;
        if (n < 2 || lengths.Length < n - 1 || !IsFinite(target))
            return Result.Skipped;

        float totalLength = 0f;
        for (int i = 0; i < n - 1; i++) totalLength += lengths[i];
        if (!(totalLength > Epsilon))
            return Result.Skipped;

        iterations = iterations > 0 ? iterations : 10;
        tolerance = tolerance > 0f ? tolerance : 1e-3f;

        Vector3 root = positions[0];

        // Unreachable: straighten the chain towards the target (Algorithm 1, lines 1.4-1.12), then respect limits.
        if (Vector3.Distance(root, target) >= totalLength)
        {
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 dir = target - positions[i];
                if (!TryNormalize(dir, out dir))
                    dir = FallbackDirection(positions, i);
                positions[i + 1] = positions[i] + dir * lengths[i];
                ApplyLimit(positions, lengths, limits, i);
            }
            return Result.Unreachable;
        }

        for (int iter = 0; iter < iterations; iter++)
        {
            if (Vector3.Distance(positions[n - 1], target) <= tolerance)
                return Result.Reached;

            // Backward: effector -> root.
            positions[n - 1] = target;
            for (int i = n - 2; i >= 0; i--)
            {
                Vector3 dir = positions[i] - positions[i + 1];
                if (!TryNormalize(dir, out dir))
                    dir = -FallbackDirection(positions, i);
                positions[i] = positions[i + 1] + dir * lengths[i];
            }

            // Forward: root -> effector, applying joint limits.
            positions[0] = root;
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 dir = positions[i + 1] - positions[i];
                if (!TryNormalize(dir, out dir))
                    dir = FallbackDirection(positions, i);
                positions[i + 1] = positions[i] + dir * lengths[i];
                ApplyLimit(positions, lengths, limits, i);
            }

            for (int i = 0; i < n; i++)
            {
                if (!IsFinite(positions[i]))
                    return Result.Skipped;
            }
        }

        return Vector3.Distance(positions[n - 1], target) <= tolerance ? Result.Reached : Result.MaxIterations;
    }

    /// <summary>Constrains segment <paramref name="i"/> -> i+1 relative to the parent segment i-1 -> i.</summary>
    private static void ApplyLimit(Span<Vector3> positions, ReadOnlySpan<float> lengths, ReadOnlySpan<FabrikJointLimit> limits, int i)
    {
        if (i <= 0 || i >= limits.Length || i >= positions.Length - 1)
            return;

        ref readonly var limit = ref limits[i];
        if (limit.Type == IKConstraintType.None)
            return;

        if (!TryNormalize(positions[i] - positions[i - 1], out Vector3 parentDir) ||
            !TryNormalize(positions[i + 1] - positions[i], out Vector3 childDir))
            return;

        Vector3 constrained = limit.Type switch
        {
            IKConstraintType.Cone => ConstrainCone(parentDir, childDir, limit.MaxConeRadians),
            IKConstraintType.Hinge => ConstrainHinge(parentDir, childDir, limit),
            _ => childDir
        };

        if (IsFinite(constrained))
            positions[i + 1] = positions[i] + constrained * lengths[i];
    }

    public static Vector3 ConstrainCone(Vector3 parentDir, Vector3 childDir, float maxRadians)
    {
        float dot = Math.Clamp(Vector3.Dot(parentDir, childDir), -1f, 1f);
        float angle = MathF.Acos(dot);
        if (angle <= maxRadians)
            return childDir;

        Vector3 axis = Vector3.Cross(parentDir, childDir);
        if (!TryNormalize(axis, out axis))
            axis = AnyPerpendicular(parentDir); // child points straight back along the parent: pick any side

        return Vector3.Normalize(Vector3.Transform(parentDir, Quaternion.CreateFromAxisAngle(axis, maxRadians)));
    }

    /// <summary>
    /// Keeps the child in the hinge plane (perpendicular to the axis) and clamps its signed angle from the parent
    /// direction to [min, max]. Always re-projects, so an in-range but off-plane child is flattened onto the plane.
    /// </summary>
    public static Vector3 ConstrainHinge(Vector3 parentDir, Vector3 childDir, in FabrikJointLimit limit)
    {
        Vector3 axis = limit.HingeAxis;

        if (!TryNormalize(parentDir - axis * Vector3.Dot(parentDir, axis), out Vector3 refDir))
            return childDir; // parent segment lies along the hinge axis: the hinge angle is undefined

        float signedAngle = 0f;
        if (TryNormalize(childDir - axis * Vector3.Dot(childDir, axis), out Vector3 childProj))
        {
            float cos = Math.Clamp(Vector3.Dot(refDir, childProj), -1f, 1f);
            float sin = Vector3.Dot(Vector3.Cross(refDir, childProj), axis);
            signedAngle = MathF.Atan2(sin, cos);
        }

        float clamped = Math.Clamp(signedAngle, limit.MinHingeRadians, limit.MaxHingeRadians);
        return Vector3.Normalize(Vector3.Transform(refDir, Quaternion.CreateFromAxisAngle(axis, clamped)));
    }

    /// <summary>Shortest-arc rotation taking <paramref name="from"/> onto <paramref name="to"/>; identity for degenerate input.</summary>
    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        if (!TryNormalize(from, out Vector3 f) || !TryNormalize(to, out Vector3 t))
            return Quaternion.Identity;

        float dot = Math.Clamp(Vector3.Dot(f, t), -1f, 1f);
        if (dot > 1f - 1e-6f)
            return Quaternion.Identity;

        if (dot < -1f + 1e-6f)
            return Quaternion.CreateFromAxisAngle(AnyPerpendicular(f), MathF.PI);

        Vector3 axis = Vector3.Normalize(Vector3.Cross(f, t));
        Quaternion q = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot)));
        return IsFinite(q) ? q : Quaternion.Identity;
    }

    private static Vector3 FallbackDirection(ReadOnlySpan<Vector3> positions, int i)
    {
        // Coincident joints: keep going the way the previous segment went, else straight up.
        if (i > 0 && TryNormalize(positions[i] - positions[i - 1], out Vector3 prev))
            return prev;
        return Vector3.UnitY;
    }

    public static Vector3 AnyPerpendicular(Vector3 v)
    {
        Vector3 other = MathF.Abs(v.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        return Vector3.Normalize(Vector3.Cross(v, other));
    }

    public static bool TryNormalize(Vector3 v, out Vector3 normalized)
    {
        float lenSq = v.LengthSquared();
        if (!(lenSq > EpsilonSq) || !float.IsFinite(lenSq))
        {
            normalized = default;
            return false;
        }
        normalized = v / MathF.Sqrt(lenSq);
        return true;
    }

    public static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    public static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}

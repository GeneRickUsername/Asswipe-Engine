using System.Numerics;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Shared.Extensions;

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

        PreBendHinges(positions, limits);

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

            UnfoldHinges(positions, limits);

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

    /// <summary>
    /// After the backward pass, a hinge joint can end up folded the wrong way (a knee bending forwards). The forward
    /// pass only turns child segments, so it would pin such a joint straight at its limit and never reach the target.
    /// Instead the joint is reflected across the line through its two neighbours, which keeps both segment lengths and
    /// both neighbours where they are and puts the bend on the allowed side.
    /// </summary>
    private static void UnfoldHinges(Span<Vector3> positions, ReadOnlySpan<FabrikJointLimit> limits)
    {
        for (int j = 1; j < positions.Length - 1 && j < limits.Length; j++)
        {
            ref readonly var limit = ref limits[j];
            if (limit.Type != IKConstraintType.Hinge || limit.MinHingeRadians < 0f)
                continue; // only hinges that cannot bend both ways have a "wrong" side

            if (!TryNormalize(positions[j] - positions[j - 1], out Vector3 parentDir) ||
                !TryNormalize(positions[j + 1] - positions[j], out Vector3 childDir))
                continue;

            Vector3 axis = limit.HingeAxis;
            float sin = Vector3.Dot(Vector3.Cross(parentDir, childDir), axis);
            if (sin >= -1e-4f)
                continue;

            Vector3 a = positions[j - 1];
            if (!TryNormalize(positions[j + 1] - a, out Vector3 line))
                continue;

            Vector3 foot = a + line * Vector3.Dot(positions[j] - a, line);
            positions[j] = 2f * foot - positions[j];
        }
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
    /// <summary>
    /// FABRIK keeps whatever bend direction the chain starts with, and a straight chain has none, so after an
    /// unreachable frame (fully extended) a knee or elbow would bend whichever way rounding pushes it, typically past
    /// its hinge limit, where the clamp then pins it straight and the target is never reached. Hinge joints sitting at
    /// (or beyond) their lower limit are therefore pre-bent a few degrees into their allowed range before iterating,
    /// rotating the rest of the chain rigidly about that joint.
    /// </summary>
    private static void PreBendHinges(Span<Vector3> positions, ReadOnlySpan<FabrikJointLimit> limits)
    {
        const float minBend = 5f * MathF.PI / 180f;
        int n = positions.Length;

        for (int i = 1; i < n - 1 && i < limits.Length; i++)
        {
            ref readonly var limit = ref limits[i];
            if (limit.Type != IKConstraintType.Hinge || limit.MaxHingeRadians <= limit.MinHingeRadians)
                continue;

            if (!TryNormalize(positions[i] - positions[i - 1], out Vector3 parentDir) ||
                !TryNormalize(positions[i + 1] - positions[i], out Vector3 childDir))
                continue;

            Vector3 axis = limit.HingeAxis;
            if (!TryNormalize(parentDir - axis * Vector3.Dot(parentDir, axis), out Vector3 refDir) ||
                !TryNormalize(childDir - axis * Vector3.Dot(childDir, axis), out Vector3 childProj))
                continue;

            float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(refDir, childProj), axis), Math.Clamp(Vector3.Dot(refDir, childProj), -1f, 1f));
            float floor = limit.MinHingeRadians + MathF.Min(minBend, 0.5f * (limit.MaxHingeRadians - limit.MinHingeRadians));
            if (angle >= floor)
                continue;

            Quaternion turn = Quaternion.CreateFromAxisAngle(axis, floor - angle);
            Vector3 pivot = positions[i];
            for (int k = i + 1; k < n; k++)
                positions[k] = pivot + Vector3.Transform(positions[k] - pivot, turn);
        }
    }

    public static Vector3 ConstrainHinge(Vector3 parentDir, Vector3 childDir, in FabrikJointLimit limit)
    {
        if (limit.AllowTwist)
            return ConstrainTwistingHinge(parentDir, childDir, limit);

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

    /// <summary>
    /// <see cref="FabrikJointLimit.AllowTwist"/> hinge: keep the child in the plane it already spans with the parent,
    /// put it on the side <see cref="FabrikJointLimit.HingeAxis"/> allows (mirroring within that plane), and clamp the
    /// bend angle to [min, max].
    /// </summary>
    public static Vector3 ConstrainTwistingHinge(Vector3 parentDir, Vector3 childDir, in FabrikJointLimit limit)
    {
        Vector3 axis = limit.HingeAxis;
        Vector3 normal = Vector3.Cross(parentDir, childDir);
        if (!TryNormalize(normal, out normal))
        {
            // Straight (or fully folded): bend about the hinge axis made perpendicular to the parent.
            if (!TryNormalize(axis - parentDir * Vector3.Dot(axis, parentDir), out normal))
                return childDir;
        }
        else if (Vector3.Dot(normal, axis) < 0f)
        {
            normal = -normal; // bent to the forbidden side: same plane, other side
        }

        float bend = MathF.Acos(Math.Clamp(Vector3.Dot(parentDir, childDir), -1f, 1f));
        if (Vector3.Dot(Vector3.Cross(parentDir, childDir), normal) < 0f) bend = -bend;

        float clamped = Math.Clamp(MathF.Abs(bend), MathF.Max(0f, limit.MinHingeRadians), MathF.Max(0f, limit.MaxHingeRadians));
        return Vector3.Normalize(Vector3.Transform(parentDir, Quaternion.CreateFromAxisAngle(normal, clamped)));
    }

    /// <summary>Shortest-arc rotation taking <paramref name="from"/> onto <paramref name="to"/>; identity for degenerate input.</summary>
    /// <summary>
    /// Turns every middle joint about the line through its two neighbours so it bends toward <paramref name="poleDirection"/>
    /// (world space). Bone lengths, the root and the effector are unchanged, as is how far each joint is bent; only the plane
    /// of the bend changes. This is the usual FABRIK pole constraint: run it on the start pose so the solver works in the
    /// intended plane, and on the result so elbows point back and knees point forward whatever the solve converged to.
    /// </summary>
    public static void OrientToPole(Span<Vector3> positions, Vector3 poleDirection)
    {
        if (positions.Length < 3 || !(poleDirection.LengthSquared() > EpsilonSq) || !IsFinite(poleDirection))
            return;

        for (int i = 1; i < positions.Length - 1; i++)
        {
            Vector3 a = positions[i - 1];
            Vector3 axis = positions[i + 1] - a;
            if (!(axis.LengthSquared() > EpsilonSq)) continue;
            axis = Vector3.Normalize(axis);

            Vector3 joint = positions[i] - a;
            Vector3 jointPerp = joint - axis * Vector3.Dot(joint, axis);
            Vector3 polePerp = poleDirection - axis * Vector3.Dot(poleDirection, axis);

            // A straight joint has no bend plane to turn, and a pole along the limb gives no direction.
            if (!(jointPerp.LengthSquared() > 1e-10f) || !(polePerp.LengthSquared() > EpsilonSq)) continue;

            jointPerp = Vector3.Normalize(jointPerp);
            polePerp = Vector3.Normalize(polePerp);
            float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(jointPerp, polePerp), axis), Vector3.Dot(jointPerp, polePerp));
            if (!float.IsFinite(angle)) continue;

            positions[i] = a + Vector3.Transform(joint, Quaternion.CreateFromAxisAngle(axis, angle));
        }
    }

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


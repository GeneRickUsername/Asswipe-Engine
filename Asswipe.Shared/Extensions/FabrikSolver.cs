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
    /// <param name="rootReference">Direction limit[0] (the source bone's) is measured from: where the first segment starts
    /// out (its animated or rest direction). Zero leaves the source bone free.</param>
    public static Result Solve(
        Span<Vector3> positions,
        ReadOnlySpan<float> lengths,
        Vector3 target,
        int iterations,
        float tolerance,
        ReadOnlySpan<FabrikJointLimit> limits = default,
        Vector3 rootReference = default,
        bool distributeBend = false)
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
                ApplyLimit(positions, lengths, limits, i, rootReference);
            }
            return Result.Unreachable;
        }

        if (distributeBend)
        {
            // Spines: every joint takes the same turn (FABRIK passes would gather the bend at the effector end), then each
            // joint is held to its range and any rest is handed on by coordinate descent.
            UniformBend(positions, lengths, target, iterations, tolerance, limits, rootReference);
            if (Vector3.Distance(positions[n - 1], target) > tolerance && HasAnatomical(limits, n))
                RefineCcd(positions, lengths, target, iterations, tolerance, limits, rootReference);
            for (int i = 0; i < n; i++)
                if (!IsFinite(positions[i])) return Result.Skipped;
            return Vector3.Distance(positions[n - 1], target) <= tolerance ? Result.Reached : Result.MaxIterations;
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
                ApplyLimit(positions, lengths, limits, i, rootReference);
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
    /// Bends a chain evenly toward <paramref name="target"/> by damped least squares (Jacobian pseudo-inverse IK): each step
    /// turns every joint by the smallest set of rotations that moves the effector toward the target, which shares the turn
    /// about equally between the joints, then holds each joint to its range (root first, carrying the chain). A spine
    /// leaning toward a head target bends at every vertebra instead of only at the neck, as FABRIK would.
    /// </summary>
    private static void UniformBend(Span<Vector3> positions, ReadOnlySpan<float> lengths, Vector3 target, int iterations, float tolerance,
        ReadOnlySpan<FabrikJointLimit> limits, Vector3 rootReference)
    {
        int n = positions.Length;
        float total = 0f;
        for (int i = 0; i < n - 1; i++) total += lengths[i];
        float damping = 0.05f * total; // metres: keeps steps sane near full reach
        const float maxStep = 0.2f;    // radians per joint per step

        for (int it = 0; it < Math.Max(8, iterations * 2); it++)
        {
            Vector3 e = target - positions[n - 1];
            if (e.Length() <= tolerance) break;

            // A = sum_i J_i J_i^T + damping^2 I, with J_i w = w x r_i (r_i = effector - joint i): J_i J_i^T = |r|^2 I - r r^T.
            float a00 = damping * damping, a11 = a00, a22 = a00, a01 = 0f, a02 = 0f, a12 = 0f;
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 r = positions[n - 1] - positions[i];
                float rr = r.LengthSquared();
                a00 += rr - r.X * r.X; a11 += rr - r.Y * r.Y; a22 += rr - r.Z * r.Z;
                a01 -= r.X * r.Y; a02 -= r.X * r.Z; a12 -= r.Y * r.Z;
            }
            var m = new Matrix4x4(a00, a01, a02, 0, a01, a11, a12, 0, a02, a12, a22, 0, 0, 0, 0, 1);
            if (!Matrix4x4.Invert(m, out var inv)) break;
            Vector3 y = Vector3.Transform(e, inv);

            // w_i = J_i^T y = r_i x y, applied root first (each turn carries the joints below it).
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 w = Vector3.Cross(positions[n - 1] - positions[i], y);
                float angle = w.Length();
                if (!(angle > 1e-9f) || !float.IsFinite(angle)) continue;
                RotateFrom(positions, i + 1, positions[i], Quaternion.CreateFromAxisAngle(w / angle, MathF.Min(angle, maxStep)));
            }
            for (int i = 0; i < n - 1; i++) HoldJoint(positions, limits, i, rootReference);
        }
    }

    /// <summary>Holds joint <paramref name="i"/> to its limit, turning the rest of the chain with it.</summary>
    private static void HoldJoint(Span<Vector3> positions, ReadOnlySpan<FabrikJointLimit> limits, int i, Vector3 rootReference)
    {
        if (i >= limits.Length || limits[i].Type == IKConstraintType.None) return;
        Vector3 pivot = positions[i];
        if (!TryNormalize(positions[i + 1] - pivot, out var dir)) return;
        Vector3 parentDir;
        if (limits[i].UsesRestFrame) parentDir = i > 0 && TryNormalize(pivot - positions[i - 1], out var pd) ? pd : Vector3.Zero;
        else if (i == 0) { if (!TryNormalize(rootReference, out parentDir)) return; }
        else if (!TryNormalize(pivot - positions[i - 1], out parentDir)) return;
        Vector3 limited = ConstrainDirection(parentDir, dir, limits[i]);
        if (IsFinite(limited) && Vector3.Dot(limited, dir) < 1f - 1e-7f)
            RotateFrom(positions, i + 1, pivot, FromToRotation(dir, limited));
    }

    private static bool HasAnatomical(ReadOnlySpan<FabrikJointLimit> limits, int n)
    {
        for (int i = 0; i < n - 1 && i < limits.Length; i++)
            if (limits[i].UsesRestFrame) return true;
        return false;
    }

    /// <summary>
    /// When the even bend leaves the target short because a joint hit its range (a neck at its limit), the joints that
    /// still have room take the rest. A few cyclic
    /// coordinate descent sweeps (effector to root, each joint turns the rest of the chain toward the target and is then
    /// held to its own range) hand the remaining error to the joints that still have room. Only runs when the chain has
    /// anatomical limits and the even bend did not reach; the result is kept only when it is closer.
    /// </summary>
    private static void RefineCcd(Span<Vector3> positions, ReadOnlySpan<float> lengths, Vector3 target, int iterations, float tolerance,
        ReadOnlySpan<FabrikJointLimit> limits, Vector3 rootReference)
    {
        int n = positions.Length;
        Span<Vector3> before = n <= 32 ? stackalloc Vector3[n] : new Vector3[n];
        positions.CopyTo(before);
        float startMiss = Vector3.Distance(positions[n - 1], target);

        for (int iter = 0; iter < iterations; iter++)
        {
            for (int i = n - 2; i >= 0; i--)
            {
                Vector3 pivot = positions[i];
                Quaternion turn = FromToRotation(positions[n - 1] - pivot, target - pivot);
                RotateFrom(positions, i + 1, pivot, turn);

                HoldJoint(positions, limits, i, rootReference);
            }
            if (Vector3.Distance(positions[n - 1], target) <= tolerance) break;
        }

        // Lengths are exact after rigid turns, but re-run one limited forward pass so every joint is held against its
        // final parent.
        for (int i = 0; i < n - 1; i++)
        {
            if (!TryNormalize(positions[i + 1] - positions[i], out Vector3 dir)) dir = FallbackDirection(positions, i);
            Vector3 old = positions[i + 1];
            positions[i + 1] = positions[i] + dir * lengths[i];
            ApplyLimit(positions, lengths, limits, i, rootReference);
            Vector3 moved = positions[i + 1] - old;
            if (moved.LengthSquared() > 0f)
                for (int k = i + 2; k < n; k++) positions[k] += moved; // keep the rest of the chain attached
        }

        bool finite = true;
        for (int i = 0; i < n; i++) finite &= IsFinite(positions[i]);
        if (!finite || Vector3.Distance(positions[n - 1], target) >= startMiss) before.CopyTo(positions);
    }

    private static void RotateFrom(Span<Vector3> positions, int first, Vector3 pivot, Quaternion turn)
    {
        if (turn.IsIdentity) return;
        for (int k = first; k < positions.Length; k++)
            positions[k] = pivot + Vector3.Transform(positions[k] - pivot, turn);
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

    /// <summary>
    /// Constrains segment <paramref name="i"/> -> i+1 relative to the parent segment i-1 -> i; for the source bone (i = 0)
    /// relative to <paramref name="rootReference"/> (skipped when that is zero).
    /// </summary>
    public static void ApplyLimit(Span<Vector3> positions, ReadOnlySpan<float> lengths, ReadOnlySpan<FabrikJointLimit> limits, int i,
        Vector3 rootReference = default)
    {
        if (i < 0 || i >= limits.Length || i >= positions.Length - 1)
            return;

        ref readonly var limit = ref limits[i];
        if (limit.Type == IKConstraintType.None)
            return;

        Vector3 parentDir;
        if (limit.UsesRestFrame)
        {
            // Anatomical joints are measured in their rest frame under the (solved) parent; the source joint's parent does
            // not move in this solve, so it needs no parent segment.
            parentDir = i > 0 && TryNormalize(positions[i] - positions[i - 1], out var p) ? p : Vector3.Zero;
        }
        else if (i == 0) { if (!TryNormalize(rootReference, out parentDir)) return; }
        else if (!TryNormalize(positions[i] - positions[i - 1], out parentDir)) return;
        if (!TryNormalize(positions[i + 1] - positions[i], out Vector3 childDir))
            return;

        Vector3 constrained = ConstrainDirection(parentDir, childDir, limit);

        if (IsFinite(constrained))
            positions[i + 1] = positions[i] + constrained * lengths[i];
    }

    /// <summary>
    /// A direction limited against a parent direction by <paramref name="limit"/>. Anatomical joints use the parent
    /// direction only to carry their rest frame (<see cref="FabrikJointLimit.FrameFor"/>); zero means the parent has not
    /// moved since the solve started.
    /// </summary>
    public static Vector3 ConstrainDirection(Vector3 parentDir, Vector3 childDir, in FabrikJointLimit limit) => limit.Type switch
    {
        IKConstraintType.Cone => ConstrainCone(parentDir, childDir, limit.MaxConeRadians),
        IKConstraintType.Hinge => ConstrainHinge(parentDir, childDir, limit),
        _ when limit.UsesRestFrame => ConstrainSwing(limit.FrameFor(parentDir), childDir, limit),
        _ => childDir
    };

    /// <summary>
    /// Limits a bone direction to the swing ranges of an anatomical joint whose rest frame is <paramref name="frame"/>
    /// (+Y = the rest direction). Ellipse joints (Pivot, Condyloid, Plane, BallAndSocket) keep the direction's heading round
    /// the rest axis and pull it back to the ellipse through the four quadrant radii; a Saddle clamps its two swing angles
    /// independently.
    /// </summary>
    public static Vector3 ConstrainSwing(Quaternion frame, Vector3 childDir, in FabrikJointLimit limit)
    {
        if (!TryNormalize(childDir, out var d)) return childDir;
        Vector3 fx = Vector3.Transform(Vector3.UnitX, frame);
        Vector3 fy = Vector3.Transform(Vector3.UnitY, frame);
        Vector3 fz = Vector3.Transform(Vector3.UnitZ, frame);
        float x = Vector3.Dot(d, fx), y = Vector3.Dot(d, fy), z = Vector3.Dot(d, fz);

        if (limit.Rectangular)
        {
            // Swing about X turns +Y toward +Z; swing about Z turns +Y toward -X.
            float ax = MathF.Atan2(z, y), bz = MathF.Atan2(-x, y);
            float cax = Math.Clamp(ax, -limit.SwingXNeg, limit.SwingXPos);
            float cbz = Math.Clamp(bz, -limit.SwingZNeg, limit.SwingZPos);
            if (cax == ax && cbz == bz) return d;
            Vector3 local = Vector3.Normalize(new Vector3(-MathF.Tan(cbz), 1f, MathF.Tan(cax)));
            return Vector3.Normalize(fx * local.X + fy * local.Y + fz * local.Z);
        }

        float s = MathF.Sqrt(x * x + z * z);
        float alpha = MathF.Atan2(s, y);
        float u, v;
        if (s < 1e-6f)
        {
            if (y > 0f) return d; // on the rest axis
            // Straight back: leave toward the widest side.
            float best = MathF.Max(MathF.Max(limit.SwingXPos, limit.SwingXNeg), MathF.Max(limit.SwingZPos, limit.SwingZNeg));
            if (best == limit.SwingXPos) { u = 0f; v = 1f; }
            else if (best == limit.SwingXNeg) { u = 0f; v = -1f; }
            else if (best == limit.SwingZNeg) { u = 1f; v = 0f; }
            else { u = -1f; v = 0f; }
        }
        else { u = x / s; v = z / s; }

        // Heading +X is a turn about -Z, heading +Z a turn about +X.
        float rx = MathF.Max(u >= 0f ? limit.SwingZNeg : limit.SwingZPos, 1e-4f);
        float rz = MathF.Max(v >= 0f ? limit.SwingXPos : limit.SwingXNeg, 1e-4f);
        float radius = 1f / MathF.Sqrt(u * u / (rx * rx) + v * v / (rz * rz));
        radius = MathF.Min(radius, MathF.PI);
        if (alpha <= radius + 1e-6f) return d;
        float sa = MathF.Sin(radius), ca = MathF.Cos(radius);
        return Vector3.Normalize(fx * (u * sa) + fy * ca + fz * (v * sa));
    }

    /// <summary>
    /// Swing-twist split of a bone's local rotation relative to its rest (<paramref name="restLocal"/>): the twist about the
    /// bone's own +Y is clamped to [<paramref name="min"/>, <paramref name="max"/>] radians, the swing is kept.
    /// </summary>
    public static Quaternion ClampTwist(Quaternion local, Quaternion restLocal, float min, float max)
    {
        if (restLocal.LengthSquared() < 0.5f || !IsFinite(local)) return local;
        restLocal = Quaternion.Normalize(restLocal);
        // local = restLocal * rel (rel applied first, in the bone's rest frame).
        Quaternion rel = Quaternion.Normalize(Quaternion.Inverse(restLocal) * Quaternion.Normalize(local));
        float len = MathF.Sqrt(rel.Y * rel.Y + rel.W * rel.W);
        if (len < 1e-5f) return local; // swung 180 deg: twist is undefined
        float twist = WrapPi(2f * MathF.Atan2(rel.Y, rel.W));
        float clamped = ClampAngleToRange(twist, min, max);
        if (MathF.Abs(clamped - twist) < 1e-6f) return local;
        Quaternion twistQ = new(0f, rel.Y / len, 0f, rel.W / len);
        Quaternion swing = rel * Quaternion.Inverse(twistQ);
        Quaternion fixedRel = swing * Quaternion.CreateFromAxisAngle(Vector3.UnitY, clamped);
        Quaternion result = Quaternion.Normalize(restLocal * fixedRel);
        return IsFinite(result) ? result : local;
    }

    /// <summary>
    /// Fills the rest frames of the anatomical limits in a chain: limit j's parent is joint j-1 (its start rotation and
    /// segment), the source joint's is <paramref name="parentOfRoot"/>, which the solve does not move.
    /// <para>The pose wins over the limits: where the starting (animated) pose already has a joint outside its range (a
    /// curled roll, a deep crouch), the range is widened to include it, so IK never snaps a posed joint back but also never
    /// pushes it further out.</para>
    /// </summary>
    public static void PrepareRestFrames(Span<FabrikJointLimit> limits, ReadOnlySpan<Vector3> positions, ReadOnlySpan<Quaternion> worldRotations,
        ReadOnlySpan<Quaternion> restLocals, Quaternion parentOfRoot)
    {
        int n = Math.Min(Math.Min(limits.Length, positions.Length), Math.Min(worldRotations.Length, restLocals.Length));
        for (int j = 0; j < n; j++)
        {
            if (!limits[j].UsesRestFrame) continue;
            Quaternion parent = j == 0 ? parentOfRoot : worldRotations[j - 1];
            Vector3 parentDir = j == 0 ? Vector3.Zero : positions[j] - positions[j - 1];
            limits[j].SetFrame(restLocals[j], parent, parentDir);
            if (j + 1 < positions.Length) IncludeStart(ref limits[j], positions[j + 1] - positions[j], worldRotations[j], parent, restLocals[j]);
        }
    }

    private static void IncludeStart(ref FabrikJointLimit limit, Vector3 startDir, Quaternion startWorld, Quaternion parentWorld, Quaternion restLocal)
    {
        Quaternion frame = limit.FrameFor(Vector3.Zero); // the parent as it starts
        if (TryNormalize(startDir, out var d))
        {
            float x = Vector3.Dot(d, Vector3.Transform(Vector3.UnitX, frame));
            float y = Vector3.Dot(d, Vector3.Transform(Vector3.UnitY, frame));
            float z = Vector3.Dot(d, Vector3.Transform(Vector3.UnitZ, frame));
            const float margin = 1e-3f;
            if (limit.Rectangular)
            {
                float ax = MathF.Atan2(z, y), bz = MathF.Atan2(-x, y);
                if (ax > limit.SwingXPos) limit.SwingXPos = MathF.Min(ax + margin, 89f * MathF.PI / 180f);
                if (-ax > limit.SwingXNeg) limit.SwingXNeg = MathF.Min(-ax + margin, 89f * MathF.PI / 180f);
                if (bz > limit.SwingZPos) limit.SwingZPos = MathF.Min(bz + margin, 89f * MathF.PI / 180f);
                if (-bz > limit.SwingZNeg) limit.SwingZNeg = MathF.Min(-bz + margin, 89f * MathF.PI / 180f);
            }
            else
            {
                // Both radii of the quadrant the start lies in reach at least its swing, so the ellipse contains it.
                float alpha = MathF.Atan2(MathF.Sqrt(x * x + z * z), y) + margin;
                if (alpha > ConstrainedAlpha(limit, x, z))
                {
                    if (x >= 0f) limit.SwingZNeg = MathF.Max(limit.SwingZNeg, alpha); else limit.SwingZPos = MathF.Max(limit.SwingZPos, alpha);
                    if (z >= 0f) limit.SwingXPos = MathF.Max(limit.SwingXPos, alpha); else limit.SwingXNeg = MathF.Max(limit.SwingXNeg, alpha);
                }
            }
        }

        // Twist the bone starts with, relative to its rest.
        if (restLocal.LengthSquared() > 0.5f)
        {
            Quaternion local = Quaternion.Normalize(Quaternion.Concatenate(startWorld, Quaternion.Inverse(parentWorld)));
            Quaternion rel = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(restLocal)) * local);
            if (MathF.Sqrt(rel.Y * rel.Y + rel.W * rel.W) > 1e-5f)
            {
                float twist = WrapPi(2f * MathF.Atan2(rel.Y, rel.W));
                if (twist < limit.TwistMin) limit.TwistMin = twist - 1e-3f;
                if (twist > limit.TwistMax) limit.TwistMax = twist + 1e-3f;
            }
        }
    }

    private static float ConstrainedAlpha(in FabrikJointLimit limit, float x, float z)
    {
        float s = MathF.Sqrt(x * x + z * z);
        if (s < 1e-6f) return limit.MaxSwing;
        float u = x / s, v = z / s;
        float rx = MathF.Max(u >= 0f ? limit.SwingZNeg : limit.SwingZPos, 1e-4f);
        float rz = MathF.Max(v >= 0f ? limit.SwingXPos : limit.SwingXNeg, 1e-4f);
        return 1f / MathF.Sqrt(u * u / (rx * rx) + v * v / (rz * rz));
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

        float clamped = ClampAngleToRange(signedAngle, limit.MinHingeRadians, limit.MaxHingeRadians);
        return Vector3.Normalize(Vector3.Transform(refDir, Quaternion.CreateFromAxisAngle(axis, clamped)));
    }

    /// <summary>
    /// Clamps an angle in (-pi, pi] to [min, max], picking the limit that is nearer <em>around the circle</em>. A plain
    /// clamp sends a knee folded just past 180 deg (atan2 wraps it to about -179 deg) to the 0 deg limit, snapping the leg
    /// straight in one frame, when the 150 deg limit is only 30 deg away.
    /// </summary>
    public static float ClampAngleToRange(float angle, float min, float max)
    {
        if (angle >= min && angle <= max) return angle;
        float toMin = MathF.Abs(WrapPi(angle - min));
        float toMax = MathF.Abs(WrapPi(angle - max));
        return toMin <= toMax ? min : max;
    }

    public static float WrapPi(float a)
    {
        a %= 2f * MathF.PI;
        if (a > MathF.PI) a -= 2f * MathF.PI;
        else if (a <= -MathF.PI) a += 2f * MathF.PI;
        return a;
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
    // ---------------------------------------------------------------------------------------------------------
    // Analytic two-bone solve (hip-knee-ankle, shoulder-elbow-wrist)
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>A capsule a limb keeps out of (torso, head), in solver space. A == B makes it a sphere.</summary>
    public struct Capsule
    {
        public Vector3 A, B;
        public float Radius;
    }

    public struct TwoBoneSettings
    {
        /// <summary>
        /// The axis the middle joint flexes about (solver space): a fixed-plane hinge's own axis. The bend plane is the one
        /// through the limb most nearly perpendicular to it, and positive bends turn about it, so the joint never folds the
        /// wrong way. Zero = no axis (the current pose decides).
        /// </summary>
        public Vector3 HintNormal;
        /// <summary>
        /// Keep the bend plane the joints have in the current (animated) pose, using <see cref="HintNormal"/> only when that
        /// pose is straight: for joints whose limit leaves the plane free (twisting hinges, cones, no limit).
        /// </summary>
        public bool KeepCurrentPlane;
        /// <summary>Bend range of the middle joint in radians: 0 = straight.</summary>
        public float MinBend, MaxBend;
        /// <summary>Distance (m) before full extension where reach starts to ease out instead of snapping straight.</summary>
        public float SoftReach;
        /// <summary>Limb thickness (m) added to every avoided capsule's radius.</summary>
        public float LimbRadius;
        /// <summary>Pole vector (solver space): when <see cref="HasPole"/>, the middle joint bends toward this point.</summary>
        public Vector3 Pole;
        public bool HasPole;
    }

    /// <summary>
    /// Closed-form two-bone IK: the middle joint lies in the bend plane through the root and the target, at the one
    /// place both bone lengths allow. Unlike iterating FABRIK it has no previous-frame state, no convergence to miss and
    /// no second basin to fall into, so the same target always gives the same pose.
    /// <list type="bullet">
    /// <item>The bend amount is limited by clamping the root-to-effector distance (law of cosines), so hinge limits
    /// can never flip the joint to its other side.</item>
    /// <item>Near full extension the reach eases out over <see cref="TwoBoneSettings.SoftReach"/>, so the limb does not
    /// pop straight when a target crosses its length (the source of arm jitter with hands raised past the head).</item>
    /// <item>The bend plane comes from the middle joint's hinge axis, or from the current pose's bend for joints free to
    /// twist; the two are blended as the limb lines up with the axis, so the plane never spins.</item>
    /// <item>With capsules, a target inside one is pushed to its surface, and the bend plane is turned about the
    /// root-to-target line by the smallest angle that takes both bones out of every capsule (elbows swing out
    /// around the torso instead of cutting through it).</item>
    /// </list>
    /// </summary>
    /// <param name="positions">Three joints; [0] is the fixed root, [1] and [2] are written.</param>
    /// <param name="bendNormal">Unit normal of the solved bend plane: cross(bend side, root-to-effector), the direction a
    /// positive hinge rotation turns about.</param>
    public static Result SolveTwoBone(Span<Vector3> positions, ReadOnlySpan<float> lengths, Vector3 target, in TwoBoneSettings s,
        ReadOnlySpan<Capsule> avoid, float tolerance, out Vector3 bendNormal)
    {
        float turn = 0f;
        return SolveTwoBone(positions, lengths, target, s, avoid, tolerance, out bendNormal, ref turn);
    }

    /// <param name="avoidTurn">In: last frame's capsule-avoidance turn (radians) for this limb; out: this frame's.</param>
    public static Result SolveTwoBone(Span<Vector3> positions, ReadOnlySpan<float> lengths, Vector3 target, in TwoBoneSettings s,
        ReadOnlySpan<Capsule> avoid, float tolerance, out Vector3 bendNormal, ref float avoidTurn)
    {
        bendNormal = Vector3.UnitX;
        if (positions.Length != 3 || lengths.Length < 2 || !IsFinite(target)) return Result.Skipped;
        float l1 = lengths[0], l2 = lengths[1];
        if (!(l1 > Epsilon) || !(l2 > Epsilon)) return Result.Skipped;

        Vector3 root = positions[0];
        Vector3 wanted = target;
        // Effector is pushed out by twice the limb radius: a forearm lying from an elbow outside a convex capsule to a hand
        // exactly on its (padded) surface would otherwise dip into it along the chord.
        for (int c = 0; c < avoid.Length; c++)
            target = PushOutOfCapsule(target, root, avoid[c], 2f * s.LimbRadius);

        Vector3 d = target - root;
        float dist = d.Length();
        Vector3 axis = dist > Epsilon ? d / dist
            : TryNormalize(positions[2] - root, out var cur) ? cur : -Vector3.UnitY;

        float minBend = Math.Clamp(MathF.Min(s.MinBend, s.MaxBend), 0f, MathF.PI);
        float maxBend = Math.Clamp(MathF.Max(s.MinBend, s.MaxBend), 0f, MathF.PI - 1e-3f);
        float maxReach = MathF.Sqrt(MathF.Max(0f, l1 * l1 + l2 * l2 + 2f * l1 * l2 * MathF.Cos(minBend)));
        float minReach = MathF.Max(MathF.Abs(l1 - l2), MathF.Sqrt(MathF.Max(0f, l1 * l1 + l2 * l2 + 2f * l1 * l2 * MathF.Cos(maxBend))));
        minReach = MathF.Max(minReach, 1e-4f);

        float reach = dist;
        float soft = MathF.Min(MathF.Max(0f, s.SoftReach), 0.5f * maxReach);
        if (soft > 0f && reach > maxReach - soft)
        {
            float start = maxReach - soft;
            reach = start + soft * (1f - MathF.Exp(-(reach - start) / soft));
        }
        reach = Math.Clamp(reach, minReach, maxReach);

        Vector3 side = PoleSide(axis, s, positions);
        float a = (l1 * l1 - l2 * l2 + reach * reach) / (2f * reach);
        float h = MathF.Sqrt(MathF.Max(0f, l1 * l1 - a * a));

        float turn = 0f;
        if (avoid.Length > 0 && (avoidTurn != 0f || Penetration(root, axis, side, a, h, reach, avoid, s.LimbRadius) > 0f))
        {
            turn = TurnOutOfCapsules(root, axis, side, a, h, reach, avoid, s.LimbRadius, avoidTurn);
            side = Vector3.Transform(side, Quaternion.CreateFromAxisAngle(axis, turn));
        }
        avoidTurn = turn;

        positions[1] = root + axis * a + side * h;
        positions[2] = root + axis * reach;
        if (!TryNormalize(Vector3.Cross(side, axis), out bendNormal)) bendNormal = AnyPerpendicular(axis);
        if (!IsFinite(positions[1]) || !IsFinite(positions[2])) return Result.Skipped;

        float tol = tolerance > 0f ? tolerance : 1e-3f;
        return Vector3.Distance(positions[2], wanted) <= tol ? Result.Reached : Result.Unreachable;
    }

    /// <summary>
    /// Unit direction, perpendicular to <paramref name="axis"/>, the middle joint goes toward: from the hinge axis
    /// (<see cref="TwoBoneSettings.HintNormal"/>), or the current pose's bend (<see cref="TwoBoneSettings.KeepCurrentPlane"/>),
    /// each falling back on the other where it stops giving a direction.
    /// </summary>
    private static Vector3 PoleSide(Vector3 axis, in TwoBoneSettings s, ReadOnlySpan<Vector3> current)
    {
        Vector3 Perp(Vector3 v) => v - axis * Vector3.Dot(v, axis);

        // An explicit pole vector decides the side outright.
        if (s.HasPole && current.Length >= 1 && TryNormalize(Perp(s.Pole - current[0]), out var toPole)) return toPole;

        Vector3 kept = Vector3.Zero;
        bool hasCurrent = current.Length == 3
                          && Perp(current[1] - current[0]).Length() > 0.02f * MathF.Max(1e-3f, (current[1] - current[0]).Length())
                          && TryNormalize(Perp(current[1] - current[0]), out kept);
        if (s.KeepCurrentPlane && hasCurrent) return kept;

        if (TryNormalize(s.HintNormal, out var n))
        {
            // side = axis x n makes the bend normal n's component across the limb, so the joint flexes about n.
            Vector3 h = Vector3.Cross(axis, n);
            float w = SmoothStep(0.15f, 0.45f, h.Length());
            Vector3 blended = h;
            if (w < 1f && hasCurrent) blended = h * w + kept * (1f - w) * MathF.Max(h.Length(), 0.15f);
            if (TryNormalize(blended, out var fromHint)) return fromHint;
        }

        if (hasCurrent) return kept;
        return AnyPerpendicular(axis);
    }

    /// <summary>
    /// Pole vector for a solved chain: turns the middle joint (the one just above the effector: the elbow or the knee) about
    /// the line through its neighbours until it lies on the side of <paramref name="pole"/>. Both neighbouring joints stay
    /// where they are, so every bone length and the effector's reach are kept. Chains of fewer than three joints are left alone.
    /// </summary>
    public static bool ApplyPole(Span<Vector3> positions, Vector3 pole)
    {
        int c = positions.Length;
        if (c < 3 || !IsFinite(pole)) return false;
        int j = c - 2;
        Vector3 a = positions[j - 1], b = positions[j + 1];
        if (!TryNormalize(b - a, out var axis)) return false;
        Vector3 joint = positions[j] - a, toPole = pole - a;
        Vector3 jp = joint - axis * Vector3.Dot(joint, axis);
        Vector3 pp = toPole - axis * Vector3.Dot(toPole, axis);
        if (jp.LengthSquared() < EpsilonSq || pp.LengthSquared() < EpsilonSq) return false;
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(jp, pp), axis), Vector3.Dot(jp, pp));
        if (MathF.Abs(angle) < 1e-5f) return true;
        positions[j] = a + Vector3.Transform(joint, Quaternion.CreateFromAxisAngle(axis, angle));
        return true;
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public static Vector3 ClosestOnSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float len2 = ab.LengthSquared();
        if (len2 < EpsilonSq) return a;
        return a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / len2, 0f, 1f);
    }

    /// <summary>A point inside the capsule (grown by <paramref name="pad"/>) moved straight out to its surface.</summary>
    public static Vector3 PushOutOfCapsule(Vector3 p, Vector3 root, in Capsule c, float pad)
    {
        float r = c.Radius + pad;
        Vector3 q = ClosestOnSegment(p, c.A, c.B);
        Vector3 off = p - q;
        float dist = off.Length();
        if (dist >= r) return p;
        if (!TryNormalize(off, out var dir))
        {
            // On the capsule's axis: push toward the limb's root side.
            Vector3 toRoot = root - q;
            Vector3 capAxis = c.B - c.A;
            if (capAxis.LengthSquared() > EpsilonSq) toRoot -= Vector3.Normalize(capAxis) * Vector3.Dot(toRoot, Vector3.Normalize(capAxis));
            dir = TryNormalize(toRoot, out var t) ? t : Vector3.UnitX;
        }
        return q + dir * r;
    }

    /// <summary>Deepest intrusion (m) of either bone into any capsule for a bend toward <paramref name="side"/>.</summary>
    private static float Penetration(Vector3 root, Vector3 axis, Vector3 side, float a, float h, float reach, ReadOnlySpan<Capsule> avoid, float pad)
    {
        Vector3 mid = root + axis * a + side * h;
        Vector3 end = root + axis * reach;
        float worst = 0f;
        // Samples along both bones; the root itself is skipped (a shoulder may sit at the torso's edge).
        for (int k = 1; k <= 8; k++)
        {
            float t = k / 8f;
            Vector3 p = k <= 4 ? Vector3.Lerp(root, mid, t * 2f) : Vector3.Lerp(mid, end, (t - 0.5f) * 2f);
            for (int c = 0; c < avoid.Length; c++)
            {
                float depth = avoid[c].Radius + pad - Vector3.Distance(p, ClosestOnSegment(p, avoid[c].A, avoid[c].B));
                if (depth > worst) worst = depth;
            }
        }
        return worst;
    }

    /// <summary>Most the avoidance turn eases back toward the plain pole side per solve (radians).</summary>
    public const float AvoidRelaxPerSolve = 6f * MathF.PI / 180f;

    /// <summary>
    /// Most the avoidance turn may swing per solve to get clear (radians). When a limb has to go round to the other side
    /// of the head or torso, it takes a few frames to get there (brushing the capsule on the way) instead of popping.
    /// </summary>
    public const float AvoidEscapePerSolve = 8f * MathF.PI / 180f;

    /// <summary>
    /// Turn of the bend side about the root-to-target line that keeps both bones out of every capsule, continuing from
    /// last frame's turn (<paramref name="previousTurn"/>): when that is blocked, the nearest clear angle on either side
    /// of it (5 deg steps, then refined); when it is clear, it eases back toward the pole's own side by at most
    /// <see cref="AvoidRelaxPerSolve"/>, as far as stays clear. The elbow therefore slides around the torso instead of
    /// jumping between the two ways round. When nothing clears, the least-penetrating turn is used.
    /// </summary>
    private static float TurnOutOfCapsules(Vector3 root, Vector3 axis, Vector3 side, float a, float h, float reach, ReadOnlySpan<Capsule> avoid, float pad, float previousTurn)
    {
        const float step = 5f * MathF.PI / 180f;
        float Depth(float angle, ReadOnlySpan<Capsule> caps) =>
            Penetration(root, axis, Vector3.Transform(side, Quaternion.CreateFromAxisAngle(axis, angle)), a, h, reach, caps, pad);

        float prev = float.IsFinite(previousTurn) ? WrapPi(previousTurn) : 0f;
        if (Depth(prev, avoid) <= 0f)
        {
            if (prev == 0f) return 0f;
            float goal = MathF.Abs(prev) <= AvoidRelaxPerSolve ? 0f : prev - MathF.Sign(prev) * AvoidRelaxPerSolve;
            if (Depth(goal, avoid) <= 0f) return goal;
            float clearAt = prev, blockedAt = goal;
            for (int it = 0; it < 10; it++)
            {
                float m = 0.5f * (clearAt + blockedAt);
                if (Depth(m, avoid) <= 0f) clearAt = m; else blockedAt = m;
            }
            return clearAt;
        }

        float bestAngle = prev, bestDepth = Depth(prev, avoid);
        for (int k = 1; k <= 72; k++)
        {
            float up = prev + k * step, down = prev - k * step;
            float du = Depth(up, avoid), dd = Depth(down, avoid);
            if (du <= 0f || dd <= 0f)
            {
                // Both open at once: take the one leaning back toward the pole's own side.
                bool useUp = du <= 0f && (dd > 0f || MathF.Abs(WrapPi(up)) <= MathF.Abs(WrapPi(down)));
                float blockedAt = useUp ? up - step : down + step, clearAt = useUp ? up : down;
                for (int it = 0; it < 10; it++)
                {
                    float m = 0.5f * (clearAt + blockedAt);
                    if (Depth(m, avoid) <= 0f) clearAt = m; else blockedAt = m;
                }
                return Escape(prev, clearAt);
            }
            if (du < bestDepth) { bestDepth = du; bestAngle = up; }
            if (dd < bestDepth) { bestDepth = dd; bestAngle = down; }
        }
        return Escape(prev, bestAngle);
    }

    private static float Escape(float prev, float wanted)
    {
        float move = WrapPi(wanted - prev);
        if (prev != 0f && MathF.Abs(move) > AvoidEscapePerSolve) move = MathF.Sign(move) * AvoidEscapePerSolve;
        return WrapPi(prev + move);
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


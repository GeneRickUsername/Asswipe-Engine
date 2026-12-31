using System.Numerics;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// Closes a finger on a surface: it bends from open toward shut, and each bone stops where it touches. The place on the surface under
/// the fingertip is then an effector, and FABRIK brings the pad onto it within the joints' limits. It is slow (a few milliseconds) and
/// is meant to be done once for each grip.
/// </summary>
public static class FingerFit
{
    public const int Steps = 24;
    private const int Spreads = 9;
    /// <summary>A surface farther from the fingertip than this isn't held (m).</summary>
    public const float Near = 0.03f;

    /// <summary>The joints' own turns. <paramref name="triangles"/> are three corners each, in the hand's axes; the finger's pad ends <paramref name="gap"/> off them.</summary>
    public static Quaternion[] Close(Finger finger, ReadOnlySpan<Vector3> triangles, float gap = 0f)
    {
        int n = finger.Bones.Length;
        var turns = (Quaternion[])finger.Open.Clone();
        Span<Vector3> joints = stackalloc Vector3[n + 1];
        Span<Quaternion> worlds = stackalloc Quaternion[n];
        Span<bool> stopped = stackalloc bool[n];
        stopped.Clear();
        float radius = finger.Radius + gap;
        if (finger.Target is { } pad)
        {
            // It goes past the surface on its way (into the trigger guard), so it starts from the bend that brings it nearest.
            float nearest = float.MaxValue;
            var bent = new Quaternion[n];
            for (int step = 0; step < Steps * Steps * Spreads; step++)
            {
                // The knuckle bends by itself, the joints after it together.
                for (int i = 0; i < n; i++) bent[i] = Quaternion.Slerp(finger.Open[i], finger.Shut[i], (i == 0 ? step / Steps % Steps : step % Steps) / (Steps - 1f));
                bent[0] = Quaternion.Normalize(Quaternion.Concatenate(bent[0], Spread(finger, step / (Steps * Steps) / (Spreads - 1f))));
                Place(finger, bent, joints, worlds);
                float off = Vector3.Distance(joints[n], pad);
                if (off >= nearest) continue;
                nearest = off;
                Array.Copy(bent, turns, n);
            }
            Place(finger, turns, joints, worlds);
            Reach(finger, turns, joints, worlds, pad);
            return turns;
        }

        // Only what the finger can get to counts.
        float length = radius + Near;
        foreach (var bone in finger.Bones) length += bone.Length();
        Vector3 far = new(length);
        var within = new List<Vector3>();
        for (int i = 0; i + 2 < triangles.Length; i += 3)
            if (Overlaps(finger.Knuckle - far, finger.Knuckle + far, triangles[i], triangles[i + 1], triangles[i + 2]))
                within.AddRange([triangles[i], triangles[i + 1], triangles[i + 2]]);
        triangles = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(within);

        for (int step = 1; step <= Steps; step++)
        {
            float t = step / (float)Steps;
            for (int i = 0; i < n; i++)
            {
                if (stopped[i]) continue;
                var before = turns[i];
                turns[i] = Quaternion.Slerp(finger.Open[i], finger.Shut[i], t);
                Place(finger, turns, joints, worlds);
                // What this joint moves is itself and everything beyond it.
                int touching = -1;
                for (int k = i; k < n && touching < 0; k++)
                    if (Touches(joints[k], joints[k + 1], triangles, radius)) touching = k;
                if (touching < 0) continue;
                turns[i] = before;
                for (int k = 0; k <= touching; k++) stopped[k] = true;
            }
        }

        Place(finger, turns, joints, worlds);
        if (Nearest(joints[n], triangles, out var surface, out var normal) && Vector3.Distance(surface, joints[n]) < Near + radius)
            Reach(finger, turns, joints, worlds, surface + normal * radius);
        return turns;
    }

    /// <summary>The knuckle's turn to the side: from one end of its limit (0) to the other (1).</summary>
    private static Quaternion Spread(Finger finger, float at)
    {
        if (finger.Limits.Length == 0 || finger.Limits[0].Type == IKConstraintType.None) return Quaternion.Identity;
        float degrees = finger.Limits[0].SwingZMinDegrees + (finger.Limits[0].SwingZMaxDegrees - finger.Limits[0].SwingZMinDegrees) * at;
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, finger.Rest[0])), degrees * MathF.PI / 180f);
    }

    /// <summary>Where the joints and the fingertip are for these turns.</summary>
    public static void Place(Finger finger, ReadOnlySpan<Quaternion> turns, Span<Vector3> joints, Span<Quaternion> worlds)
    {
        joints[0] = finger.Knuckle;
        var above = finger.Above;
        for (int i = 0; i < finger.Bones.Length; i++)
        {
            worlds[i] = above = Quaternion.Normalize(Quaternion.Concatenate(turns[i], above));
            joints[i + 1] = joints[i] + Vector3.Transform(finger.Bones[i], above);
        }
    }

    private static void Reach(Finger finger, Quaternion[] turns, Span<Vector3> joints, Span<Quaternion> worlds, Vector3 target)
    {
        int n = finger.Bones.Length;
        Span<float> lengths = stackalloc float[n];
        FabrikSolver.MeasureLengths(joints, lengths);
        Span<FabrikJointLimit> limits = new FabrikJointLimit[n + 1];
        for (int i = 0; i < n && i < finger.Limits.Length; i++)
            if (finger.Limits[i].Type != IKConstraintType.None) limits[i] = FabrikJointLimit.From(finger.Limits[i], worlds[i]);
        FabrikSolver.PrepareRestFrames(limits, joints, worlds, finger.Rest, finger.Above);
        Vector3 first = joints[1] - joints[0];
        FabrikSolver.Solve(joints, lengths, target, 24, 0.0003f, limits, first);

        // Each bone takes the shortest way from where it pointed to where it points now, and doesn't roll.
        var above = finger.Above;
        for (int i = 0; i < n; i++)
        {
            var now = Quaternion.Normalize(Quaternion.Concatenate(turns[i], above));
            var turned = Quaternion.Normalize(Quaternion.Concatenate(now, FabrikSolver.FromToRotation(Vector3.Transform(finger.Bones[i], now), joints[i + 1] - joints[i])));
            if (FabrikSolver.IsFinite(turned)) now = turned;
            turns[i] = Quaternion.Normalize(Quaternion.Concatenate(now, Quaternion.Inverse(above)));
            above = now;
        }
    }

    private static bool Touches(Vector3 from, Vector3 to, ReadOnlySpan<Vector3> triangles, float radius)
    {
        const int samples = 3;
        for (int s = 1; s <= samples; s++)
        {
            var p = Vector3.Lerp(from, to, s / (float)samples);
            Vector3 low = p - new Vector3(radius), high = p + new Vector3(radius);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                if (Overlaps(low, high, triangles[i], triangles[i + 1], triangles[i + 2]) &&
                    Vector3.DistanceSquared(p, ClosestPoint(p, triangles[i], triangles[i + 1], triangles[i + 2])) < radius * radius) return true;
        }
        return false;
    }

    private static bool Overlaps(Vector3 low, Vector3 high, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 min = Vector3.Min(a, Vector3.Min(b, c)), max = Vector3.Max(a, Vector3.Max(b, c));
        return min.X <= high.X && min.Y <= high.Y && min.Z <= high.Z && max.X >= low.X && max.Y >= low.Y && max.Z >= low.Z;
    }

    /// <summary>The nearest point of the surface, and the way out of it toward <paramref name="p"/>.</summary>
    public static bool Nearest(Vector3 p, ReadOnlySpan<Vector3> triangles, out Vector3 surface, out Vector3 normal)
    {
        surface = normal = default;
        float best = float.MaxValue;
        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            var q = ClosestPoint(p, triangles[i], triangles[i + 1], triangles[i + 2]);
            float d = Vector3.DistanceSquared(p, q);
            if (d >= best) continue;
            best = d;
            surface = q;
            if (!FabrikSolver.TryNormalize(p - q, out normal)) FabrikSolver.TryNormalize(Vector3.Cross(triangles[i + 1] - triangles[i], triangles[i + 2] - triangles[i]), out normal);
        }
        return best < float.MaxValue;
    }

    /// <summary>The point of a triangle nearest to <paramref name="p"/>.</summary>
    public static Vector3 ClosestPoint(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
        float sum = va + vb + vc;
        return MathF.Abs(sum) < 1e-20f ? a : a + ab * (vb / sum) + ac * (vc / sum);
    }
}

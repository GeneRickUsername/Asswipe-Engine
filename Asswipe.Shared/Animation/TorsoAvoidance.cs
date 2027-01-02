using System.Numerics;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Character-space capsule representing a body volume (abdomen, ribcage, head) that arms and weapons must wrap
/// cleanly around instead of clipping through during sword guards, swings, recoveries, and defensive intercepts.
/// </summary>
public readonly record struct TorsoCapsule(Vector3 A, Vector3 B, float Radius);

/// <summary>
/// Pure deterministic character-space torso/chest/head avoidance math shared by procedural combat IK,
/// sword recovery arcs, and defensive intercepts.
/// </summary>
public static class TorsoAvoidance
{
    public const float DefaultArmRadius = 0.046f;

    /// <summary>Closest point on line segment AB to point P.</summary>
    public static Vector3 ClosestPointOnSegment(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-8f) return a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / lenSq, 0f, 1f);
        return a + ab * t;
    }

    /// <summary>
    /// Builds canonical abdomen, ribcage, and head avoidance capsules from live character-space spine joints.
    /// </summary>
    public static int BuildTorsoCapsules(
        Vector3 hips, Vector3 spine, Vector3 chest, Vector3 neck, Vector3 head,
        float shoulderHalfWidth, Span<TorsoCapsule> dest, bool includeLowerTorso = true)
    {
        float shW = Math.Clamp(shoulderHalfWidth, 0.14f, 0.30f);
        int count = 0;
        if (includeLowerTorso && count < dest.Length)
            dest[count++] = new TorsoCapsule(hips, chest, shW * 0.72f);
        if (count < dest.Length)
            dest[count++] = new TorsoCapsule(spine, neck, shW * 0.78f);
        if (count < dest.Length)
            dest[count++] = new TorsoCapsule(neck, head + new Vector3(0f, 0.13f, 0f), 0.115f);
        return count;
    }

    /// <summary>
    /// Pushes <paramref name="point"/> outside every torso capsule with radial clearance <paramref name="limbRadius"/>.
    /// When near the chest midline, biases the push slightly forward (+Z) so hands wrap across the front of the torso
    /// rather than popping behind the back.
    /// </summary>
    public static Vector3 PushPointOutOfCapsules(
        Vector3 point, float limbRadius, ReadOnlySpan<TorsoCapsule> capsules, float forwardBias = 0.32f)
    {
        if (capsules.IsEmpty) return point;
        Vector3 p = point;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < capsules.Length; i++)
            {
                var c = capsules[i];
                float minDist = c.Radius + limbRadius;
                Vector3 closest = ClosestPointOnSegment(c.A, c.B, p);
                Vector3 delta = p - closest;
                // Project outward primarily in the horizontal XZ plane around the spine axis so hands slide around the chest
                Vector3 horiz = new(delta.X, 0f, delta.Z);
                float dist = delta.Length();
                if (dist >= minDist) continue;

                Vector3 pushDir;
                if (horiz.LengthSquared() > 1e-6f)
                {
                    pushDir = Vector3.Normalize(new Vector3(delta.X, delta.Y * 0.25f, delta.Z));
                    // If the hand is nearly buried inside the center of the ribcage, bias it smoothly forward (+Z)
                    if (dist < c.Radius * 0.55f && forwardBias > 0f)
                        pushDir = Vector3.Normalize(pushDir + new Vector3(0f, 0f, forwardBias));
                }
                else
                {
                    pushDir = Vector3.UnitZ;
                }

                p = closest + pushDir * (minDist + 0.002f);
            }
        }
        return p;
    }

    /// <summary>
    /// Cylindrical interpolation around the torso in the XZ plane so cross-body transitions (such as follow-through
    /// back into guard) sweep cleanly around the front of the chest instead of chording straight through the ribcage.
    /// </summary>
    public static Vector3 BlendAroundTorso(Vector3 from, Vector3 to, float t, Vector3 torsoCenter, float minFrontRadius)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t <= 1e-4f) return from;
        if (t >= 1f - 1e-4f) return to;

        Vector2 a = new(from.X - torsoCenter.X, from.Z - torsoCenter.Z);
        Vector2 b = new(to.X - torsoCenter.X, to.Z - torsoCenter.Z);
        float rA = a.Length();
        float rB = b.Length();
        if (rA < 0.05f || rB < 0.05f)
            return Vector3.Lerp(from, to, t);

        // Angle measured from +Z (forward): 0 = dead front, +pi/2 = +X left, -pi/2 = -X right
        float angA = MathF.Atan2(a.X, a.Y);
        float angB = MathF.Atan2(b.X, b.Y);
        float diff = angB - angA;
        while (diff > MathF.PI) diff -= MathF.Tau;
        while (diff < -MathF.PI) diff += MathF.Tau;

        // If the endpoints span widely across the body and the shortest arc would sweep behind the back (-Z),
        // route around the front (+Z) unless both endpoints are already behind the back.
        float midAng = angA + diff * 0.5f;
        if (MathF.Abs(midAng) > MathF.PI * 0.65f && (a.Y > -0.05f || b.Y > -0.05f))
            diff = diff > 0f ? diff - MathF.Tau : diff + MathF.Tau;

        float ang = angA + diff * t;
        float r = float.Lerp(rA, rB, t);
        float arcEnv = MathF.Sin(MathF.PI * t);
        if (MathF.Cos(ang) > -0.15f)
            r = MathF.Max(r, float.Lerp(MathF.Min(rA, rB), MathF.Max(minFrontRadius, MathF.Max(rA, rB)), arcEnv));

        float y = float.Lerp(from.Y, to.Y, t);
        return new Vector3(torsoCenter.X + MathF.Sin(ang) * r, y, torsoCenter.Z + MathF.Cos(ang) * r);
    }

    /// <summary>
    /// Computes maximum penetration depth of a two-bone arm (shoulder -> elbow -> wrist) against body capsules,
    /// sampling the elbow, forearm shaft, and mid-upper-arm, plus returning the deepest outward push normal.
    /// </summary>
    public static float MeasureArmPenetration(
        Vector3 shoulder, Vector3 elbow, Vector3 wrist, float armRadius,
        ReadOnlySpan<TorsoCapsule> capsules, out Vector3 pushNormal)
    {
        float maxPen = 0f;
        pushNormal = Vector3.Zero;
        if (capsules.IsEmpty) return 0f;

        // Sample upper arm mid, elbow, and 3 points along forearm (skip shoulder socket itself which sits next to chest).
        Span<Vector3> samples =
        [
            Vector3.Lerp(shoulder, elbow, 0.62f),
            elbow,
            Vector3.Lerp(elbow, wrist, 0.30f),
            Vector3.Lerp(elbow, wrist, 0.60f),
            Vector3.Lerp(elbow, wrist, 0.88f)
        ];

        for (int s = 0; s < samples.Length; s++)
        {
            Vector3 pt = samples[s];
            for (int c = 0; c < capsules.Length; c++)
            {
                var cap = capsules[c];
                Vector3 closest = ClosestPointOnSegment(cap.A, cap.B, pt);
                Vector3 delta = pt - closest;
                float dist = delta.Length();
                float pen = (cap.Radius + armRadius) - dist;
                if (pen > maxPen)
                {
                    maxPen = pen;
                    pushNormal = dist > 1e-5f ? delta / dist : Vector3.UnitZ;
                }
            }
        }
        return maxPen;
    }

    /// <summary>
    /// Analytical law-of-cosines two-bone arm solver with torso/chest/head capsule avoidance.
    /// Swivels the elbow around the shoulder->wrist axis to clear the ribcage first, and only nudges the wrist
    /// slightly outward/forward if the forearm would otherwise pass directly through the torso.
    /// </summary>
    public static bool SolveTwoBoneAvoidingTorso(
        Vector3 shoulder, float l1, float l2, Vector3 targetEnd, Vector3 poleDir,
        ReadOnlySpan<TorsoCapsule> capsules, float armRadius, bool pinHand,
        out Vector3 solvedMid, out Vector3 solvedEnd, out Vector3 solvedBend)
    {
        solvedMid = shoulder;
        solvedEnd = targetEnd;
        solvedBend = poleDir;
        if (l1 < 1e-4f || l2 < 1e-4f) return false;

        Vector3 handTarget = pinHand
            ? targetEnd
            : PushPointOutOfCapsules(targetEnd, armRadius + 0.010f, capsules);

        static bool SolveRaw(
            Vector3 p0, float len1, float len2, Vector3 endTarget, Vector3 pole,
            out Vector3 mid, out Vector3 clampedEnd, out Vector3 bend, out Vector3 axis)
        {
            Vector3 toEnd = endTarget - p0;
            float rawDist = toEnd.Length();
            if (rawDist < 1e-5f)
            {
                mid = clampedEnd = p0;
                bend = Vector3.UnitX;
                axis = Vector3.UnitZ;
                return false;
            }
            axis = toEnd / rawDist;
            float minDist = MathF.Abs(len1 - len2) + 0.015f;
            float maxDist = (len1 + len2) * 0.992f;
            float dist = Math.Clamp(rawDist, minDist, maxDist);
            float along = (len1 * len1 + dist * dist - len2 * len2) / (2f * dist);
            float perp = MathF.Sqrt(MathF.Max(0f, len1 * len1 - along * along));

            bend = pole - axis * Vector3.Dot(pole, axis);
            if (bend.LengthSquared() < 1e-6f)
                bend = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            bend = Vector3.Normalize(bend);

            mid = p0 + axis * along + bend * perp;
            clampedEnd = p0 + axis * dist;
            return true;
        }

        if (!SolveRaw(shoulder, l1, l2, handTarget, poleDir, out solvedMid, out solvedEnd, out solvedBend, out Vector3 axis))
            return false;

        if (capsules.IsEmpty) return true;

        float bestPen = MeasureArmPenetration(shoulder, solvedMid, solvedEnd, armRadius, capsules, out Vector3 penNorm);
        if (bestPen <= 1e-4f) return true;

        // 1. Try swiveling the elbow around the shoulder->wrist axis to find the smallest clearance angle!
        ReadOnlySpan<float> swivelDegs = [14f, -14f, 28f, -28f, 44f, -44f, 62f, -62f, 82f, -82f, 105f, -105f];
        Vector3 bestMid = solvedMid, bestEnd = solvedEnd, bestBend = solvedBend;
        Vector3 bestNorm = penNorm;
        for (int i = 0; i < swivelDegs.Length; i++)
        {
            float rad = swivelDegs[i] * (MathF.PI / 180f);
            Vector3 rotatedPole = Vector3.Transform(solvedBend, Quaternion.CreateFromAxisAngle(axis, rad));
            if (!SolveRaw(shoulder, l1, l2, handTarget, rotatedPole, out var candMid, out var candEnd, out var candBend, out _))
                continue;
            float candPen = MeasureArmPenetration(shoulder, candMid, candEnd, armRadius, capsules, out var candNorm);
            if (candPen < bestPen - 1e-4f)
            {
                bestPen = candPen;
                bestMid = candMid;
                bestEnd = candEnd;
                bestBend = candBend;
                bestNorm = candNorm;
                if (bestPen <= 1e-4f) break;
            }
        }

        solvedMid = bestMid;
        solvedEnd = bestEnd;
        solvedBend = bestBend;

        // 2. If the forearm shaft still cuts across the ribcage even at the cleanest elbow swivel (and the hand
        //    is not bore-pinned to a scabbard), gently clear the hand outward/forward along the penetration normal.
        if (!pinHand && bestPen > 0.004f)
        {
            Vector3 clearDir = bestNorm.LengthSquared() > 1e-5f ? Vector3.Normalize(bestNorm) : Vector3.UnitZ;
            // Bias slightly forward (+Z) so a cross-body hand glides in front of the chest
            clearDir = Vector3.Normalize(clearDir + new Vector3(0f, 0f, 0.25f));
            Vector3 clearedTarget = handTarget + clearDir * (bestPen + 0.014f);
            clearedTarget = PushPointOutOfCapsules(clearedTarget, armRadius + 0.010f, capsules);
            if (SolveRaw(shoulder, l1, l2, clearedTarget, bestBend, out var finalMid, out var finalEnd, out var finalBend, out _))
            {
                solvedMid = finalMid;
                solvedEnd = finalEnd;
                solvedBend = finalBend;
            }
        }

        return true;
    }
}

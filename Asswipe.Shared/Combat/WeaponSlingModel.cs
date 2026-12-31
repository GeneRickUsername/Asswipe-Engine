using System.Numerics;

namespace Asswipe.Shared.Combat;

/// <summary>Body collider capsule in character-local space used by <see cref="WeaponSlingModel"/> for zero-clipping strap wrapping.</summary>
public readonly record struct SlingBodyCapsule(Vector3 A, Vector3 B, float Radius);

/// <summary>Persistent Verlet / PBD node state for a dynamic 2-point weapon sling.</summary>
public struct WeaponSlingState
{
    public const int NodeCount = 18;
    public Vector3[]? Nodes;
    public Vector3[]? PrevNodes;
    public bool Initialized;

    public void EnsureAllocated()
    {
        if (Nodes == null || Nodes.Length != NodeCount) Nodes = new Vector3[NodeCount];
        if (PrevNodes == null || PrevNodes.Length != NodeCount) PrevNodes = new Vector3[NodeCount];
    }
}

/// <summary>
/// Pure-math 18-node Position-Based Dynamics (PBD) 2-point weapon sling solver.
/// Connects the weapon's exact <c>SlingFront</c> (near muzzle/front sight) and <c>SlingRear</c> (near buttstock) swivels
/// with an inextensible nylon/leather strap that wraps naturally around the torso, right shoulder, and left armpit,
/// arches cleanly over the head during a loop-throw / swim-through donning maneuver, and NEVER clips through the body!
/// </summary>
public static class WeaponSlingModel
{
    public const int NodeCount = WeaponSlingState.NodeCount;

    /// <summary>Default tactical 2-point strap length (m) — sized so cross-body carry sits snug while still allowing a swim-through loop!</summary>
    public const float BaseStrapLength = 1.28f;

    /// <summary>Half-thickness clearance margin of the strap webbing (m) from body capsule surfaces.</summary>
    public const float StrapThickness = 0.016f;

    /// <summary>
    /// Advances the 18-node 2-point sling in character-local space (+X left, +Y up, +Z forward) with exact endpoint locking,
    /// topology-aware torso/shoulder/overhead routing, gravity sag, inextensible length conservation, and analytical body capsule push-out.
    /// </summary>
    public static void Step(
        ref WeaponSlingState state,
        float dt,
        Vector3 frontSwivelChar,
        Vector3 rearSwivelChar,
        WeaponSlingTopology topology,
        float loopOpen01,
        float extraSlackMeters,
        ReadOnlySpan<SlingBodyCapsule> bodyCapsules,
        Vector3 torsoCenterChar,
        Vector3 headTopChar,
        bool snapToEquilibrium = false,
        Vector3? shoulderLOverride = null,
        Vector3? shoulderROverride = null)
    {
        state.EnsureAllocated();
        var nodes = state.Nodes!;
        var prev = state.PrevNodes!;

        dt = Math.Clamp(dt, 1e-4f, 0.033f);
        float directDist = Vector3.Distance(frontSwivelChar, rearSwivelChar);
        // Total strap length: adapts slightly with quick-adjust tab slack while always staying >= directDist + small physical loop
        float strapLen = MathF.Max(directDist + 0.08f, BaseStrapLength + Math.Clamp(extraSlackMeters, -0.18f, 0.55f));
        float segLen = strapLen / (NodeCount - 1);

        Vector3 shL = shoulderLOverride ?? (torsoCenterChar + new Vector3(+0.18f, 0.24f, 0f));
        Vector3 shR = shoulderROverride ?? (torsoCenterChar + new Vector3(-0.18f, 0.24f, 0f));

        // Compute ideal smooth guide curve for the current wrap topology (anchored to ACTUAL shoulders & head!)
        Span<Vector3> guide = stackalloc Vector3[NodeCount];
        BuildTopologyGuide(guide, frontSwivelChar, rearSwivelChar, topology, loopOpen01, strapLen, torsoCenterChar, shL, shR, headTopChar);

        if (!state.Initialized || snapToEquilibrium)
        {
            for (int i = 0; i < NodeCount; i++)
            {
                nodes[i] = guide[i];
                prev[i] = guide[i];
            }
            state.Initialized = true;
        }
        else
        {
            // Verlet integration with realistic damping + smooth topological routing around shoulder/torso
            const float damping = 0.84f;
            float guideStiff = topology switch
            {
                WeaponSlingTopology.PassingOverHead => 0.52f,
                WeaponSlingTopology.OpenLoopFront => 0.48f,
                WeaponSlingTopology.CrossBodyBack => 0.42f,
                WeaponSlingTopology.CrossBodyFront => 0.38f,
                WeaponSlingTopology.OverRightShoulder => 0.42f,
                _ => 0.32f,
            };
            Vector3 grav = new(0f, -9.81f, 0f);

            for (int i = 1; i < NodeCount - 1; i++)
            {
                Vector3 vel = (nodes[i] - prev[i]) * damping;
                if (vel.LengthSquared() > 0.09f) vel = Vector3.Normalize(vel) * 0.30f;
                prev[i] = nodes[i];
                Vector3 next = nodes[i] + vel + grav * (dt * dt);
                nodes[i] = Vector3.Lerp(next, guide[i], guideStiff);
            }
        }

        // Pin exact endpoints to the weapon's FrontSwivel and RearSwivel!
        nodes[0] = frontSwivelChar;
        nodes[NodeCount - 1] = rearSwivelChar;

        // 16-iteration PBD solver: inextensible length + silky-smooth webbing curvature + exact non-clipping body capsule push-out!
        int iters = snapToEquilibrium ? 24 : 16;
        for (int iter = 0; iter < iters; iter++)
        {
            for (int i = 0; i < NodeCount - 1; i++)
                SolveDistance(nodes, i, i + 1, segLen, i == 0, i + 1 == NodeCount - 1);
            for (int i = NodeCount - 2; i >= 0; i--)
                SolveDistance(nodes, i, i + 1, segLen, i == 0, i + 1 == NodeCount - 1);

            // Smooth curvature pass eliminates all kinks on catenary hangs & tight shoulder wraps!
            for (int i = 1; i < NodeCount - 1; i++)
            {
                Vector3 mid = (nodes[i - 1] + nodes[i + 1]) * 0.5f;
                nodes[i] = Vector3.Lerp(nodes[i], mid, 0.24f);
            }

            // Gentle anchor pull toward topology guide on last half of iterations so shoulder-over wrap never slides down to the waist!
            if (iter < iters - 3 && topology != WeaponSlingTopology.FreeHanging)
            {
                for (int i = 1; i < NodeCount - 1; i++)
                    nodes[i] = Vector3.Lerp(nodes[i], guide[i], 0.14f);
            }

            ResolveBodyCollisions(nodes, bodyCapsules, topology, torsoCenterChar, headTopChar);

            nodes[0] = frontSwivelChar;
            nodes[NodeCount - 1] = rearSwivelChar;
        }
    }

    /// <summary>Computes smooth twist-free ribbon normal (pointing outward from torso/loop) at segment <paramref name="segIdx"/>.</summary>
    public static Vector3 ComputeSegmentNormal(
        ReadOnlySpan<Vector3> nodes, int segIdx, Vector3 torsoCenterChar, WeaponSlingTopology topology)
    {
        Vector3 a = nodes[segIdx];
        Vector3 b = nodes[segIdx + 1];
        Vector3 tan = b - a;
        if (tan.LengthSquared() < 1e-8f) tan = Vector3.UnitZ;
        else tan = Vector3.Normalize(tan);

        Vector3 mid = (a + b) * 0.5f;
        Vector3 radial = topology == WeaponSlingTopology.PassingOverHead
            ? new Vector3(mid.X * 0.35f, 1.0f, mid.Z * 0.25f)
            : (mid - torsoCenterChar);
        if (radial.LengthSquared() < 1e-5f) radial = Vector3.UnitZ;

        // Orthogonalize radial against segment tangent so webbing lays flat against the body!
        Vector3 n = radial - tan * Vector3.Dot(radial, tan);
        if (n.LengthSquared() < 1e-5f)
        {
            Vector3 alt = MathF.Abs(tan.Y) < 0.85f ? Vector3.UnitY : Vector3.UnitX;
            n = Vector3.Cross(tan, alt);
        }
        return Vector3.Normalize(n);
    }

    /// <summary>Minimum signed clearance (m) of all interior sling nodes against all body capsules (&gt;= 0 means zero clipping!).</summary>
    public static float MinBodyClearance(ReadOnlySpan<Vector3> nodes, ReadOnlySpan<SlingBodyCapsule> capsules)
    {
        if (capsules.Length == 0 || nodes.Length < 3) return float.PositiveInfinity;
        float minC = float.PositiveInfinity;
        for (int i = 1; i < nodes.Length - 1; i++)
        {
            Vector3 p = nodes[i];
            for (int ci = 0; ci < capsules.Length; ci++)
            {
                var c = capsules[ci];
                float d = (p - ClosestPointOnSegment(p, c.A, c.B)).Length() - (c.Radius + StrapThickness);
                if (d < minC) minC = d;
            }
        }
        return minC;
    }

    /// <summary>Total polyline arc length of the solved sling nodes (m).</summary>
    public static float TotalLength(ReadOnlySpan<Vector3> nodes)
    {
        float sum = 0f;
        for (int i = 0; i < nodes.Length - 1; i++)
            sum += Vector3.Distance(nodes[i], nodes[i + 1]);
        return sum;
    }

    private static void BuildTopologyGuide(
        Span<Vector3> guide,
        Vector3 front,
        Vector3 rear,
        WeaponSlingTopology topology,
        float loopOpen01,
        float strapLen,
        Vector3 torso,
        Vector3 shL,
        Vector3 shR,
        Vector3 headTop)
    {
        float direct = Vector3.Distance(front, rear);
        float slack = MathF.Max(0.06f, strapLen - direct);
        float shoulderY = (shL.Y + shR.Y) * 0.5f;

        // Build exact anatomical collarbone/shoulder/armpit routing curve matching real 2-point tactical slings!
        Vector3 p1, p2;
        switch (topology)
        {
            case WeaponSlingTopology.CrossBodyFront:
                // Front swivel -> under LEFT armpit (+X, mid-rib) -> diagonally across upper BACK (-Z) ->
                // HIGH OVER RIGHT COLLARBONE / SHOULDER (-X, shoulderY + 0.14m, next to neck!) -> rear buttstock swivel!
                p1 = new Vector3(shL.X + 0.10f, shoulderY - 0.22f, torso.Z - 0.22f);
                p2 = new Vector3(shR.X * 0.62f, shoulderY + 0.14f, torso.Z - 0.16f);
                break;

            case WeaponSlingTopology.CrossBodyBack:
                // Rifle flat across BACK (matching step_3!):
                // Front swivel (down-left) -> under LEFT ribs (+X) -> DIAGONALLY ACROSS UPPER CHEST (+Z) ->
                // HIGH OVER RIGHT COLLARBONE / SHOULDER (-X, shoulderY + 0.14m) -> rear buttstock swivel (up-right)!
                p1 = new Vector3(shL.X + 0.08f, shoulderY - 0.24f, torso.Z + 0.24f);
                p2 = new Vector3(shR.X * 0.62f, shoulderY + 0.14f, torso.Z + 0.20f);
                break;

            case WeaponSlingTopology.OverRightShoulder:
                // American carry on right shoulder: strap drapes cleanly over top-front of right shoulder (-X)
                p1 = new Vector3(shR.X - 0.02f, shoulderY + 0.14f, torso.Z + 0.06f);
                p2 = new Vector3(shR.X - 0.04f, shoulderY - 0.18f, torso.Z + 0.19f);
                break;

            case WeaponSlingTopology.OpenLoopFront:
                // Wide unmistakable triangular swim-through loop hanging/bowing cleanly below & in front of the horizontal rifle!
                {
                    Vector3 mid = (front + rear) * 0.5f;
                    float drop = MathF.Max(0.36f, slack * 0.58f) * (0.70f + 0.45f * loopOpen01);
                    p1 = Vector3.Lerp(front, mid, 0.45f) + new Vector3(+0.06f, -drop, +0.16f * loopOpen01);
                    p2 = Vector3.Lerp(rear, mid, 0.45f) + new Vector3(-0.04f, -drop, +0.16f * loopOpen01);
                }
                break;

            case WeaponSlingTopology.PassingOverHead:
                // Throwing the open sling hoop HIGH OVER THE SKULL & RIGHT SHOULDER so head & support arm visibly swim through!
                {
                    float crownY = headTop.Y + 0.20f + 0.10f * loopOpen01;
                    p1 = new Vector3(shL.X + 0.16f, crownY - 0.04f, torso.Z - 0.06f);
                    p2 = new Vector3(shR.X - 0.08f, crownY, torso.Z - 0.16f);
                }
                break;

            default: // FreeHanging: clean smooth gravity catenary beneath the rifle
                {
                    float sag = MathF.Min(0.36f, MathF.Sqrt(MathF.Max(0.01f, strapLen * strapLen - direct * direct)) * 0.36f);
                    p1 = Vector3.Lerp(front, rear, 0.32f) + new Vector3(0f, -sag, 0.02f);
                    p2 = Vector3.Lerp(front, rear, 0.68f) + new Vector3(0f, -sag, 0.02f);
                }
                break;
        }

        for (int i = 0; i < NodeCount; i++)
        {
            float t = i / (float)(NodeCount - 1);
            guide[i] = CubicBezier(front, p1, p2, rear, t);
        }
    }

    private static void SolveDistance(Vector3[] nodes, int a, int b, float restLen, bool lockA, bool lockB)
    {
        Vector3 delta = nodes[b] - nodes[a];
        float d = delta.Length();
        if (d < 1e-6f) return;
        float diff = (d - restLen) / d;
        if (lockA && lockB) return;
        if (lockA) nodes[b] -= delta * diff;
        else if (lockB) nodes[a] += delta * diff;
        else
        {
            Vector3 corr = delta * (diff * 0.5f);
            nodes[a] += corr;
            nodes[b] -= corr;
        }
    }

    private static void ResolveBodyCollisions(
        Vector3[] nodes,
        ReadOnlySpan<SlingBodyCapsule> capsules,
        WeaponSlingTopology topology,
        Vector3 torso,
        Vector3 headTop)
    {
        if (capsules.Length == 0) return;

        for (int i = 1; i < NodeCount - 1; i++)
        {
            Vector3 p = nodes[i];
            for (int ci = 0; ci < capsules.Length; ci++)
            {
                var cap = capsules[ci];
                Vector3 closest = ClosestPointOnSegment(p, cap.A, cap.B);
                Vector3 diff = p - closest;
                float dist = diff.Length();
                float minDist = cap.Radius + StrapThickness;
                if (dist >= minDist) continue;

                Vector3 n;
                if (dist > 1e-4f)
                {
                    n = diff / dist;
                }
                else
                {
                    // Deterministic outward normal based on topology so strap never pops inside the chest!
                    n = topology switch
                    {
                        WeaponSlingTopology.CrossBodyFront => Vector3.Normalize(new Vector3(p.X - torso.X, 0.25f, -0.85f)),
                        WeaponSlingTopology.CrossBodyBack => Vector3.Normalize(new Vector3(p.X - torso.X, 0.20f, +0.85f)),
                        WeaponSlingTopology.PassingOverHead => Vector3.UnitY,
                        _ => Vector3.Normalize(new Vector3(p.X - torso.X, 0.1f, +0.9f)),
                    };
                }

                // Keep overhead throw nodes biased upward over the skull rather than sliding down through the face!
                if (topology == WeaponSlingTopology.PassingOverHead && p.Y > torso.Y + 0.12f && n.Y < 0.25f)
                    n = Vector3.Normalize(new Vector3(n.X * 0.6f, 0.85f, n.Z * 0.5f));

                p = closest + n * (minDist + 0.002f);
            }
            nodes[i] = p;
        }
    }

    private static Vector3 CubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    private static Vector3 ClosestPointOnSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq <= 1e-8f) return a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / lenSq, 0f, 1f);
        return a + ab * t;
    }
}

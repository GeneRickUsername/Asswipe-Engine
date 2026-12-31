using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Movement;

/// <summary>Result of a real-time parkour vault obstacle scan.</summary>
public struct VaultCandidate
{
    public bool Valid;
    public VaultKind Kind;
    public float ObstacleHeight;
    public float ObstacleDepth;
    public float ApproachAngleDeg;
    /// <summary>+1 = left hand / left-side lead; -1 = right hand / right-side lead.</summary>
    public float Mirror;
    /// <summary>Outward horizontal normal of the obstacle's front face (points back toward runner).</summary>
    public Vector3 FrontNormal;
    /// <summary>Unit travel direction across the obstacle.</summary>
    public Vector3 VaultForward;
    /// <summary>Exact 3D world coordinate on top of the obstacle where the primary hand plants.</summary>
    public Vector3D<double> HandAnchorWorld;
    /// <summary>World landing/exit target just past the far edge of the obstacle.</summary>
    public Vector3D<double> ExitWorld;
    public float Duration;
}

/// <summary>Scored Assassin's Creed-style eject / hop target (side eject, back eject, tic-tac redirect).</summary>
public struct EjectCandidate
{
    public bool Valid;
    public Vector3D<double> TargetWorld;
    public Vector3 LaunchVelocity;
    public float Score;
}

/// <summary>Detected horizontal swing bar or vertical pole/pipe for Stage 5B pole swings &amp; laché.</summary>
public struct PoleCandidate
{
    public bool Valid;
    public bool IsVertical;
    public Vector3D<double> AnchorWorld;
    public Vector3 Axis;
    public Vector3 SwingForward;
    public float Side;
}

/// <summary>
/// Stage 5A Predictive Parkour Scanner &amp; Context-Preservation Rules:
/// classifies obstacles for biomechanical vaults (<see cref="VaultKind"/>), scores AC-style side/back eject targets,
/// and enforces momentum-context preservation so tangential wall-runs or beam runs are NEVER hijacked into unwanted grabs.
/// </summary>
public static class ParkourScanner
{
    /// <summary>
    /// Returns true when the player is intentionally running tangentially along a wall or beam direction rather than
    /// pushing inward to grab it. Used to prevent accidental ledge/climb/scramble hijacks during wall-runs and beam runs!
    /// </summary>
    public static bool ShouldPreserveTangentialRun(Vector3 wish, Vector3 velocity, Vector3 wallNormal, Vector3 up)
    {
        Vector3 n = wallNormal - up * Vector3.Dot(wallNormal, up);
        if (n.LengthSquared() < 1e-5f) return false;
        n = Vector3.Normalize(n);
        Vector3 into = -n;

        Vector3 flatWish = wish - up * Vector3.Dot(wish, up);
        Vector3 flatVel = velocity - up * Vector3.Dot(velocity, up);
        float wishLen = flatWish.Length();
        float velLen = flatVel.Length();

        if (wishLen > 0.15f)
        {
            Vector3 wDir = flatWish / wishLen;
            float intoDot = Vector3.Dot(wDir, into);
            // Pushing clearly INTO the wall (> ~55 deg toward normal): player WANTS to engage/grab it!
            if (intoDot > 0.56f) return false;
            // Moving roughly parallel along the wall (or angling slightly away) with forward travel: PRESERVE the run!
            if (MathF.Abs(intoDot) <= 0.56f) return true;
        }

        if (velLen > 2.2f)
        {
            Vector3 vDir = flatVel / velLen;
            if (MathF.Abs(Vector3.Dot(vDir, into)) < 0.45f) return true;
        }
        return false;
    }

    /// <summary>
    /// Pure biomechanical vault classifier (Maldonado et al. 2018/2020): chooses Safety, Speed, Kong, Lazy, or Dash
    /// from obstacle dimensions, approach kinematics, free hands, and timing.
    /// </summary>
    public static VaultKind ClassifyVault(
        float obstacleHeight,
        float obstacleDepth,
        float approachSpeed,
        float approachAngleDeg,
        int freeHands,
        bool earlyJumpPressed)
    {
        if (freeHands <= 0) return VaultKind.None;

        // Oblique diagonal approach (30°..72° off normal) -> Lazy Vault (overlapping two-hand transfer, preserves corner flow!)
        if (approachAngleDeg >= 30f && approachAngleDeg <= 72f && freeHands >= 2 && obstacleHeight <= 1.20f && obstacleDepth <= 1.15f)
            return VaultKind.Lazy;

        // Slow approach or single free hand on tall/awkward rail -> Safety / Step Vault (highest stability)
        if (approachSpeed < 3.1f || (freeHands == 1 && approachSpeed < 3.6f))
            return VaultKind.Safety;

        // Fast linear approach over a deep obstacle (0.78..1.75 m) with 2 free hands -> Kong / Monkey Vault!
        if (freeHands >= 2 && obstacleDepth >= 0.78f && approachSpeed >= 3.8f)
            return VaultKind.Kong;

        // High-speed approach over thin/medium rail with an early Jump tap -> Dash Vault (feet-first + rear hand push)!
        if (freeHands >= 2 && earlyJumpPressed && approachSpeed >= 4.4f && obstacleDepth <= 0.72f && obstacleHeight <= 1.10f)
            return VaultKind.Dash;

        // Fast linear approach over thin/medium rail -> Speed Vault (single-hand lateral scissor, ~95% speed retention!)
        if (approachSpeed >= 3.1f && obstacleDepth <= 0.92f)
            return VaultKind.Speed;

        return freeHands >= 2 ? VaultKind.Kong : VaultKind.Safety;
    }

    /// <summary>Computes biomechanical vault duration (s) matched to vault technique and approach speed.</summary>
    public static float VaultDuration(VaultKind kind, float approachSpeed, float obstacleDepth)
    {
        float spd = Math.Clamp(approachSpeed, 2.2f, 8.5f);
        float depthScale = Math.Clamp(0.85f + obstacleDepth * 0.25f, 0.85f, 1.35f);
        return kind switch
        {
            VaultKind.Speed => Math.Clamp(0.32f * (4.5f / spd) * depthScale, 0.24f, 0.44f),
            VaultKind.Dash => Math.Clamp(0.34f * (4.8f / spd) * depthScale, 0.26f, 0.46f),
            VaultKind.Kong => Math.Clamp(0.42f * (4.8f / spd) * depthScale, 0.32f, 0.56f),
            VaultKind.Lazy => Math.Clamp(0.44f * (4.0f / spd) * depthScale, 0.34f, 0.58f),
            VaultKind.Safety => Math.Clamp(0.46f * (3.2f / spd) * depthScale, 0.34f, 0.62f),
            _ => 0.38f,
        };
    }

    /// <summary>
    /// Scans immediately ahead of the runner for a vaultable railing, crate, wall, or barrier using multi-height raycasts.
    /// Rejects walls taller than <see cref="ProceduralMotionConfigComponent.VaultMaxHeight"/> and solid platforms deeper than 1.75 m.
    /// </summary>
    public static bool TryScanVault(
        IWorldQuery query,
        Vector3D<double> feetPos,
        Vector3 up,
        Vector3 moveDir,
        float approachSpeed,
        int freeHands,
        bool earlyJumpPressed,
        in ProceduralMotionConfigComponent cfg,
        out VaultCandidate result)
    {
        result = default;
        if (freeHands <= 0) return false;

        Vector3 dir = moveDir - up * Vector3.Dot(moveDir, up);
        if (dir.LengthSquared() < 1e-4f) return false;
        dir = Vector3.Normalize(dir);

        float minH = Math.Clamp(cfg.VaultMinHeight > 0.2f ? cfg.VaultMinHeight : 0.42f, 0.30f, 0.80f);
        float maxH = Math.Clamp(cfg.VaultMaxHeight > 0.7f ? cfg.VaultMaxHeight : 1.35f, 0.90f, 1.55f);
        float probeReach = Math.Clamp(0.75f + approachSpeed * 0.14f, 0.85f, 1.55f);

        // 1. Find front face of obstacle around waist height (0.62m) or knee height (0.45m)
        Vector3D<double> waistOrigin = feetPos + (up * 0.62f).ToDouble();
        bool hitFront = query.RaycastWorld(waistOrigin, dir, probeReach, out var frontHit);
        if (!hitFront)
        {
            Vector3D<double> lowOrigin = feetPos + (up * 0.45f).ToDouble();
            hitFront = query.RaycastWorld(lowOrigin, dir, probeReach, out frontHit);
        }
        if (!hitFront) return false;
        if (MathF.Abs(Vector3.Dot(frontHit.Normal, up)) > 0.45f) return false; // Ramp/floor, not an obstacle face

        Vector3 frontN = frontHit.Normal - up * Vector3.Dot(frontHit.Normal, up);
        if (frontN.LengthSquared() < 1e-5f) return false;
        frontN = Vector3.Normalize(frontN);
        Vector3 into = -frontN;

        float cosAng = Math.Clamp(Vector3.Dot(dir, into), -1f, 1f);
        if (cosAng < 0.30f) return false; // Glancing >72° off normal — preserve tangential run!
        float angleDeg = MathF.Acos(cosAng) * (180f / MathF.PI);

        // 2. Measure exact obstacle top height just past the front face
        float topProbeStart = maxH + 0.35f;
        float frontDist = frontHit.Distance;
        Vector3D<double> topOrigin = feetPos + (dir * (frontDist + 0.16f) + up * topProbeStart).ToDouble();
        if (!query.RaycastWorld(topOrigin, -up, topProbeStart - minH + 0.12f, out var topHit)) return false;
        if (Vector3.Dot(topHit.Normal, up) < 0.55f) return false;

        float obsHeight = topProbeStart - topHit.Distance;
        if (obsHeight < minH || obsHeight > maxH) return false;

        // 3. Ensure clear air directly above the obstacle top (no wall/ceiling blocking the vault arc!)
        Vector3D<double> clearOrigin = feetPos + (up * (obsHeight + 0.38f)).ToDouble();
        if (query.RaycastWorld(clearOrigin, dir, frontDist + 0.85f, out _)) return false;

        // 4. Measure obstacle depth (find where the top ends so we only vault finite railings/blocks/cars, not infinite rooftops!)
        float obsDepth = 0f;
        bool foundFarDrop = false;
        const float maxVaultDepth = 1.70f;
        for (float d = 0.25f; d <= maxVaultDepth + 0.25f; d += 0.22f)
        {
            Vector3D<double> scanO = feetPos + (dir * (frontDist + d) + up * (obsHeight + 0.22f)).ToDouble();
            bool stillTop = query.RaycastWorld(scanO, -up, 0.42f, out var sHit) && Vector3.Dot(sHit.Normal, up) > 0.50f;
            if (!stillTop)
            {
                obsDepth = MathF.Max(0.12f, d - 0.12f);
                foundFarDrop = true;
                break;
            }
        }
        if (!foundFarDrop || obsDepth > maxVaultDepth) return false;

        // 5. Verify body clearance on the far side of the obstacle
        float exitDist = frontDist + obsDepth + 0.55f;
        Vector3D<double> farCheck = feetPos + (dir * exitDist + up * (obsHeight + 0.25f)).ToDouble();
        if (query.RaycastWorld(farCheck, up, 0.95f, out _)) return false;

        // Compute far-side ground height (if there's a drop beyond, exit softly into airborne descent/roll!)
        Vector3D<double> exitWorld = feetPos + (dir * exitDist).ToDouble();
        if (query.RaycastWorld(farCheck, -up, obsHeight + 0.85f, out var farGround) && Vector3.Dot(farGround.Normal, up) > 0.55f)
            exitWorld = farCheck - (up * farGround.Distance).ToDouble();

        var kind = ClassifyVault(obsHeight, obsDepth, approachSpeed, angleDeg, freeHands, earlyJumpPressed);
        if (kind == VaultKind.None) return false;

        // Hand anchor lies on top of the obstacle: near lip for Safety/Speed/Lazy, far edge for Kong/Dash!
        float handDepthFrac = kind switch
        {
            VaultKind.Kong => 0.82f,
            VaultKind.Dash => 0.85f,
            VaultKind.Speed => 0.42f,
            VaultKind.Lazy => 0.45f,
            _ => 0.38f,
        };
        Vector3D<double> handAnchor = feetPos + (dir * (frontDist + obsDepth * handDepthFrac) + up * obsHeight).ToDouble();

        // Mirror side: for oblique approaches choose the near-side hand; for linear approaches pick naturally from right/left cross
        Vector3 right = Vector3.Cross(dir, up);
        float sideDot = right.LengthSquared() > 1e-4f ? Vector3.Dot(Vector3.Normalize(right), frontN) : 0f;
        float mirror = sideDot >= 0f ? 1f : -1f;

        result = new VaultCandidate
        {
            Valid = true,
            Kind = kind,
            ObstacleHeight = obsHeight,
            ObstacleDepth = obsDepth,
            ApproachAngleDeg = angleDeg,
            Mirror = mirror,
            FrontNormal = frontN,
            VaultForward = dir,
            HandAnchorWorld = handAnchor,
            ExitWorld = exitWorld,
            Duration = VaultDuration(kind, approachSpeed, obsDepth),
        };
        return true;
    }

    /// <summary>
    /// Assassin's Creed predictive eject target scorer: when kicking off a wall, ledge, or climb (Side Eject / Back Eject / Tic-Tac),
    /// scans the desired launch cone for reachable opposing walls, ledges, or platforms and solves a clean physics-respecting ballistic
    /// launch velocity that lands the character naturally onto the target without teleporting!
    /// </summary>
    public static bool TryFindEjectTarget(
        IWorldQuery query,
        Vector3D<double> pos,
        Vector3 up,
        Vector3 wishDir,
        Vector3 awayNormal,
        float baseOutSpeed,
        float baseUpSpeed,
        float gravity,
        out EjectCandidate best)
    {
        best = default;
        Vector3 seek = wishDir - up * Vector3.Dot(wishDir, up);
        if (seek.LengthSquared() < 0.04f) seek = awayNormal;
        seek = Vector3.Normalize(seek);
        if (Vector3.Dot(seek, awayNormal) < -0.25f) seek = Vector3.Normalize(awayNormal + seek * 0.45f);

        Vector3 right = Vector3.Cross(seek, up);
        right = right.LengthSquared() > 1e-5f ? Vector3.Normalize(right) : Vector3.UnitX;

        ReadOnlySpan<float> yawOffsets = [0f, -0.26f, 0.26f, -0.52f, 0.52f];
        ReadOnlySpan<float> heights = [0.6f, 1.35f, 2.05f];
        const float maxScanDist = 3.8f;

        float bestScore = -1e9f;
        for (int yi = 0; yi < yawOffsets.Length; yi++)
        {
            float a = yawOffsets[yi];
            Vector3 dir = Vector3.Normalize(seek * MathF.Cos(a) + right * MathF.Sin(a));
            for (int hi = 0; hi < heights.Length; hi++)
            {
                Vector3D<double> probeO = pos + (up * heights[hi]).ToDouble();
                if (!query.RaycastWorld(probeO, dir, maxScanDist, out var hit)) continue;
                if (hit.Distance < 0.65f) continue;

                // Score alignment with player's wish, ideal jump distance (~1.5..3.0 m), and elevation gain
                float align = Vector3.Dot(dir, seek);
                float distBonus = 1f - MathF.Abs(hit.Distance - 2.1f) / 2.2f;
                float score = align * 2.4f + distBonus * 1.1f + (heights[hi] - 0.8f) * 0.25f;
                if (score <= bestScore) continue;

                Vector3D<double> targetW = probeO + (dir * MathF.Max(0.4f, hit.Distance - 0.35f)).ToDouble();
                Vector3 disp = (targetW - pos).ToFloat();
                Vector3 dispH = disp - up * Vector3.Dot(disp, up);
                float dy = Vector3.Dot(disp, up);
                float distH = dispH.Length();
                float flightT = Math.Clamp(distH / MathF.Max(2.8f, baseOutSpeed), 0.24f, 0.62f);

                float reqOut = Math.Clamp(distH / flightT, baseOutSpeed * 0.65f, baseOutSpeed * 1.25f);
                float reqUp = Math.Clamp((dy + 0.5f * gravity * flightT * flightT) / flightT, baseUpSpeed * 0.72f, baseUpSpeed * 1.22f);

                bestScore = score;
                best = new EjectCandidate
                {
                    Valid = true,
                    TargetWorld = targetW,
                    LaunchVelocity = (distH > 1e-3f ? dispH / distH : dir) * reqOut + up * reqUp,
                    Score = score,
                };
            }
        }
        return best.Valid;
    }

    /// <summary>
    /// Stage 5B Contextual Pole Scanner: detects overhead horizontal swing bars (open air above &amp; below a thin bar)
    /// when airborne, or thin vertical poles/pipes (open air on both sides) beside a runner/jumper for AC corner whips &amp; pole climbs.
    /// Context-preserving: never grabs a beam you are standing on top of or running smoothly along!
    /// </summary>
    public static bool TryScanPole(
        IWorldQuery query,
        Vector3D<double> feetPos,
        Vector3 up,
        Vector3 forward,
        Vector3 hVel,
        bool grounded,
        out PoleCandidate found)
    {
        found = default;
        Vector3 fwd = forward - up * Vector3.Dot(forward, up);
        if (fwd.LengthSquared() < 1e-4f) return false;
        fwd = Vector3.Normalize(fwd);
        Vector3 right = Vector3.Cross(fwd, up);
        right = right.LengthSquared() > 1e-5f ? Vector3.Normalize(right) : Vector3.UnitX;

        // 1. Horizontal overhead swing bar (airborne only so we never hijack running under a low beam on the floor!)
        if (!grounded)
        {
            Vector3D<double> reachOrigin = feetPos + (up * 1.92f).ToDouble();
            if (query.RaycastWorld(reachOrigin, fwd, 0.85f, out var barHit))
            {
                Vector3D<double> hitPt = reachOrigin + (fwd * barHit.Distance).ToDouble();
                Vector3D<double> back = hitPt - (fwd * 0.14f).ToDouble();
                // Thin horizontal bar: open air 0.24m ABOVE and 0.24m BELOW!
                bool openAbove = !query.RaycastWorld(back + (up * 0.24f).ToDouble(), fwd, 0.42f, out _);
                bool openBelow = !query.RaycastWorld(back - (up * 0.24f).ToDouble(), fwd, 0.42f, out _);
                if (openAbove && openBelow)
                {
                    Vector3 barNorm = barHit.Normal - up * Vector3.Dot(barHit.Normal, up);
                    Vector3 swingFwd = barNorm.LengthSquared() > 1e-4f ? Vector3.Normalize(-barNorm) : fwd;
                    if (Vector3.Dot(swingFwd, fwd) < 0f) swingFwd = -swingFwd;
                    Vector3 barAxis = Vector3.Cross(up, swingFwd);
                    barAxis = barAxis.LengthSquared() > 1e-4f ? Vector3.Normalize(barAxis) : right;
                    found = new PoleCandidate
                    {
                        Valid = true,
                        IsVertical = false,
                        AnchorWorld = hitPt,
                        Axis = barAxis,
                        SwingForward = swingFwd,
                        Side = 1f,
                    };
                    return true;
                }
            }
        }

        // 2. Vertical pole / pipe (open air on BOTH left and right of a thin vertical column at chest height!)
        Vector3D<double> chest = feetPos + (up * 1.25f).ToDouble();
        ReadOnlySpan<(Vector3 Dir, float Side)> probes =
        [
            (fwd, 1f),
            (Vector3.Normalize(fwd + right * 0.65f), -1f), // Pole on RIGHT (-X in char space)
            (Vector3.Normalize(fwd - right * 0.65f), +1f), // Pole on LEFT (+X in char space)
        ];
        for (int i = 0; i < probes.Length; i++)
        {
            var (pDir, sideSign) = probes[i];
            if (!query.RaycastWorld(chest, pDir, 0.78f, out var pHit)) continue;
            if (MathF.Abs(Vector3.Dot(pHit.Normal, up)) > 0.35f) continue;

            Vector3D<double> pt = chest + (pDir * pHit.Distance).ToDouble();
            Vector3 pRight = Vector3.Cross(pDir, up);
            if (pRight.LengthSquared() < 1e-5f) continue;
            pRight = Vector3.Normalize(pRight);
            Vector3D<double> back = pt - (pDir * 0.16f).ToDouble();

            bool openL = !query.RaycastWorld(back - (pRight * 0.22f).ToDouble(), pDir, 0.40f, out _);
            bool openR = !query.RaycastWorld(back + (pRight * 0.22f).ToDouble(), pDir, 0.40f, out _);
            bool hasHeight = query.RaycastWorld(back + (up * 0.55f).ToDouble(), pDir, 0.40f, out _);
            if (openL && openR && hasHeight)
            {
                found = new PoleCandidate
                {
                    Valid = true,
                    IsVertical = true,
                    AnchorWorld = pt,
                    Axis = up,
                    SwingForward = fwd,
                    Side = sideSign,
                };
                return true;
            }
        }
        return false;
    }
}

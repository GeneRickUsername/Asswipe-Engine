using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the Stage 5A biomechanical wall-parkour evaluator (Horizontal Wall-Run, Vertical Wall Scramble, Tic-Tac).</summary>
public struct ParametricWallParkourInput
{
    public WallParkourKind Kind;
    /// <summary>Continuous stride cycle phase (0..1 looping) for wall-run / wall-scramble, or 0..1 progress for Tic-Tac.</summary>
    public float Phase;
    /// <summary>+1 = wall is on character's RIGHT (-X in char space); -1 = wall is on character's LEFT (+X in char space).</summary>
    public float WallSide;
    /// <summary>Distance from character centerline to wall plane (m).</summary>
    public float WallDistance;
    /// <summary>Speed along the wall (m/s) for horizontal runs, or upward speed (m/s) for vertical scrambles.</summary>
    public float WallSpeed;
    /// <summary>0..1 wall-hold momentum fraction (fades bank &amp; traction as run runs out of speed).</summary>
    public float WallHold;
    public ProceduralMotionConfigComponent? Config;

    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>Pure-procedural Stage 5A Wall Parkour sample in character-local space (+Z forward, +Y up, +X left).</summary>
public struct ParametricWallParkourSample
{
    public bool Active;
    public float BlendWeight;

    public Vector3 HipPosChar;
    public float TrunkPitchRad;
    public float TrunkYawRad;
    public float TrunkRollRad;
    public float SpinePitchRad;
    public float ChestPitchRad;
    public float NeckPitchRad;

    public Vector3 LeftFootChar;
    public Vector3 RightFootChar;
    public Vector3 LeftKneePoleChar;
    public Vector3 RightKneePoleChar;
    public float LeftAnklePitchRad;
    public float RightAnklePitchRad;

    public Vector3 LeftHandChar;
    public Vector3 RightHandChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;

    /// <summary>True when left/right foot is planted onto the vertical wall plane.</summary>
    public bool LeftFootOnWall;
    public bool RightFootOnWall;
    /// <summary>True when left/right hand is trailing / brushing / clawing the vertical wall plane.</summary>
    public bool LeftHandOnWall;
    public bool RightHandOnWall;
}

/// <summary>
/// Pure-procedural Stage 5A Wall Parkour evaluator grounded in:
/// <list type="bullet">
/// <item>Horizontal Wall Run: body bank angle into wall for friction cone (F_N &gt;= mg/mu), alternating wall footstrikes, and trailing wall-side stabilizing hand.</item>
/// <item>Lawson (2015, CU Boulder) Vertical Wall Run / Scramble: explosive alternating knee-drive wall kicks paired with high-reaching scramble arms probing for a top lip.</item>
/// <item>Tic-Tac Wall Kick-Off: crisp 120-150 ms elastic single-foot wall compression &amp; extension redirecting CoM outward/upward.</item>
/// </list>
/// </summary>
public static class ParametricWallParkourModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    public static ParametricWallParkourSample Evaluate(in ParametricWallParkourInput input)
    {
        if (input.Kind == WallParkourKind.None) return default;

        var cfg = input.Config ?? ProceduralMotionConfigComponent.Default;
        // Note: character-local +X is LEFT, -X is RIGHT!
        // WallSide = +1 (wall on RIGHT) -> wall sits at X = -wallDist; WallSide = -1 (wall on LEFT) -> wall sits at X = +wallDist.
        float wallSide = input.WallSide >= 0f ? 1f : -1f;
        float wallXSign = -wallSide; // Sign of X toward the wall in character-local space!
        float wallDist = Math.Clamp(input.WallDistance > 0.15f ? input.WallDistance : 0.56f, 0.32f, 0.85f);
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float hold = Math.Clamp(input.WallHold > 0f ? input.WallHold : 1f, 0.15f, 1f);

        return input.Kind switch
        {
            WallParkourKind.VerticalScramble => EvaluateVerticalScramble(input.Phase, wallDist, input.WallSpeed, footY, hipX, hipY, shW),
            WallParkourKind.TicTacKick => EvaluateTicTac(input.Phase, wallSide, wallXSign, wallDist, footY, hipX, hipY, shW),
            _ => EvaluateHorizontalRun(input.Phase, wallSide, wallXSign, wallDist, input.WallSpeed, hold, cfg, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Horizontal Wall Run: Banked torso, wall-planted stride feet, & TRAILING WALL-SIDE HAND!
    // =========================================================================================================

    private static ParametricWallParkourSample EvaluateHorizontalRun(
        float phase, float wallSide, float wallXSign, float wallDist, float speed, float hold,
        in ProceduralMotionConfigComponent cfg, float footY, float hipX, float hipY, float shW)
    {
        float p = phase - MathF.Floor(phase);
        float thetaL = p * MathF.Tau;
        float thetaR = (p + 0.5f) * MathF.Tau;

        float bankDeg = Math.Clamp(cfg.WallRunBankDeg > 5f ? cfg.WallRunBankDeg : 28f, 10f, 48f) * (0.55f + 0.45f * hold);
        float trailW = Math.Clamp(cfg.WallRunTrailHandWeight > 0f ? cfg.WallRunTrailHandWeight : 0.85f, 0f, 1f);
        float strideLen = Math.Clamp(0.42f + speed * 0.055f, 0.42f, 0.78f);

        // Pelvis banks AWAY from wall (-wallXSign) while feet plant firmly onto the wall plane (+wallXSign * wallDist)!
        float bounce = MathF.Abs(MathF.Sin(thetaL)) * 0.045f;
        Vector3 hip = new(-wallXSign * 0.10f * hold, hipY - 0.06f + bounce, 0.04f);

        // Roll banks upper body away from wall so leg thrust drives normal force into wall friction cone (F_N >= mg/mu)
        float trunkPitch = (14f + 6f * hold) * Deg;
        float trunkRoll = -wallXSign * bankDeg * Deg;
        float trunkYaw = wallXSign * 10f * Deg; // Slight chest openness toward wall for trailing hand!
        float spPitch = 8f * Deg;
        float chPitch = 5f * Deg;
        float neckPitch = -16f * Deg;

        // Feet: wall plane sits at X = wallXSign * wallDist!
        // During stance (sin <= 0), foot presses against wall surface with plantarflexed toe-off;
        // during swing (sin > 0), knee drives forward-up off the wall!
        Vector3 WallFoot(float theta, float sideX, out bool onWall, out float anklePitch)
        {
            float s = MathF.Sin(theta);
            float c = MathF.Cos(theta);
            onWall = s <= 0.18f;
            float swing = MathF.Max(0f, s);
            float xOnWall = wallXSign * (wallDist - 0.04f);
            float xSwing = sideX * hipX + wallXSign * (wallDist * 0.42f);
            float x = float.Lerp(xOnWall, xSwing, Smoother01(swing / 0.85f));
            float y = footY + 0.16f + 0.24f * swing;
            float z = -c * strideLen * 0.52f;
            anklePitch = (onWall ? (16f - 10f * c) : -8f) * Deg;
            return new Vector3(x, y, z);
        }

        Vector3 footL = WallFoot(thetaL, +1f, out bool lWall, out float ankL);
        Vector3 footR = WallFoot(thetaR, -1f, out bool rWall, out float ankR);

        // ARMS:
        // - Wall-side hand (matching wallXSign): TRAILS softly along the wall surface ahead of shoulder (palm grazing wall)!
        // - Outer hand: drives rhythmically opposite the outer leg for angular momentum balance!
        bool leftIsWallSide = wallSide < 0f; // Wall on LEFT -> Left hand trails wall!
        float outerPhase = leftIsWallSide ? thetaL : thetaR; // Opposite outer leg
        float trailBob = MathF.Sin(thetaL * 2f) * 0.04f;
        Vector3 trailHand = new(
            wallXSign * (wallDist - 0.03f),
            hip.Y + 0.34f + trailBob,
            0.24f + 0.06f * MathF.Cos(thetaL));
        Vector3 outerHand = hip + new Vector3(
            -wallXSign * (shW + 0.16f),
            0.14f + 0.16f * MathF.Sin(outerPhase),
            0.16f + 0.30f * MathF.Cos(outerPhase));
        Vector3 wallHandBlended = Vector3.Lerp(
            hip + new Vector3(wallXSign * (shW + 0.12f), 0.18f, 0.20f),
            trailHand,
            trailW);

        Vector3 kneePoleL = Vector3.Normalize(new Vector3(-wallXSign * 0.35f + 0.12f, 0.30f, 0.88f));
        Vector3 kneePoleR = Vector3.Normalize(new Vector3(-wallXSign * 0.35f - 0.12f, 0.30f, 0.88f));
        Vector3 elbowPoleWall = Vector3.Normalize(new Vector3(-wallXSign * 0.45f, -0.45f, -0.76f));
        Vector3 elbowPoleOuter = Vector3.Normalize(new Vector3(-wallXSign * 0.60f, -0.35f, -0.70f));

        return new ParametricWallParkourSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = trunkYaw,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = kneePoleL,
            RightKneePoleChar = kneePoleR,
            LeftAnklePitchRad = ankL,
            RightAnklePitchRad = ankR,
            LeftHandChar = leftIsWallSide ? wallHandBlended : outerHand,
            RightHandChar = leftIsWallSide ? outerHand : wallHandBlended,
            LeftElbowPoleChar = leftIsWallSide ? elbowPoleWall : elbowPoleOuter,
            RightElbowPoleChar = leftIsWallSide ? elbowPoleOuter : elbowPoleWall,
            LeftFootOnWall = lWall,
            RightFootOnWall = rWall,
            LeftHandOnWall = leftIsWallSide && trailW > 0.25f,
            RightHandOnWall = !leftIsWallSide && trailW > 0.25f,
        };
    }

    // =========================================================================================================
    // 2. Vertical Wall Run / Arm-and-Leg Scramble (Lawson 2015, CU Boulder)
    // =========================================================================================================

    private static ParametricWallParkourSample EvaluateVerticalScramble(
        float phase, float wallDist, float upSpeed, float footY, float hipX, float hipY, float shW)
    {
        float p = phase - MathF.Floor(phase);
        float thetaL = p * MathF.Tau;
        float thetaR = (p + 0.5f) * MathF.Tau;
        float wallZ = Math.Clamp(wallDist, 0.36f, 0.72f);

        // Character faces the wall (+Z): hips stay tight to wall so foot friction drives straight UP!
        Vector3 hip = new(MathF.Sin(thetaL) * 0.03f, hipY - 0.08f + MathF.Abs(MathF.Cos(thetaL)) * 0.04f, -0.06f);

        float trunkPitch = 18f * Deg; // Leaning slightly into the wall face
        float trunkYaw = MathF.Sin(thetaL) * 10f * Deg;
        float spPitch = 10f * Deg;
        float chPitch = 6f * Deg;
        float neckPitch = -32f * Deg; // Looking UP toward the top ledge!

        // Explosive alternating wall kicks: foot pushes down/into wall (+Z = wallZ), opposite knee drives high!
        Vector3 ScrambleFoot(float theta, float sideX, out bool onWall, out float anklePitch)
        {
            float s = MathF.Sin(theta);
            float c = MathF.Cos(theta);
            onWall = c >= -0.10f; // Front half of cycle plants firmly on wall face!
            float z = onWall ? wallZ - 0.04f : wallZ - 0.22f;
            float y = footY + 0.34f + 0.30f * s;
            anklePitch = (onWall ? (18f - 14f * s) : -10f) * Deg;
            return new Vector3(sideX * (hipX + 0.04f), y, z);
        }

        Vector3 footL = ScrambleFoot(thetaL, +1f, out bool lWall, out float ankL);
        Vector3 footR = ScrambleFoot(thetaR, -1f, out bool rWall, out float ankR);

        // Alternating high-reaching scramble arms (contralateral to feet) clawing up the wall toward a lip!
        Vector3 ScrambleHand(float theta, float sideX, out bool onWall)
        {
            float reach = MathF.Sin(theta); // +1 reaching very high above head!
            onWall = reach > -0.15f;
            float y = hip.Y + 0.68f + 0.28f * reach;
            float z = onWall ? wallZ - 0.05f : wallZ - 0.18f;
            return new Vector3(sideX * (shW + 0.06f), y, z);
        }

        Vector3 handL = ScrambleHand(thetaR, +1f, out bool lhWall);
        Vector3 handR = ScrambleHand(thetaL, -1f, out bool rhWall);

        return new ParametricWallParkourSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = trunkYaw,
            TrunkRollRad = 0f,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.45f, 0.22f, 0.86f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.45f, 0.22f, 0.86f)),
            LeftAnklePitchRad = ankL,
            RightAnklePitchRad = ankR,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.55f, -0.55f, -0.62f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.55f, -0.55f, -0.62f)),
            LeftFootOnWall = lWall,
            RightFootOnWall = rWall,
            LeftHandOnWall = lhWall,
            RightHandOnWall = rhWall,
        };
    }

    // =========================================================================================================
    // 3. Tic-Tac Wall Kick-Off: Crisp ~140 ms wall plant -> elastic outward/upward pivot kick!
    // =========================================================================================================

    private static ParametricWallParkourSample EvaluateTicTac(
        float phase, float wallSide, float wallXSign, float wallDist,
        float footY, float hipX, float hipY, float shW)
    {
        float u = Math.Clamp(phase, 0f, 1f);
        // 0.00..0.42: compression into wall plant; 0.42..1.00: explosive outward/upward push-off!
        float comp = u < 0.42f ? Smoother01(u / 0.42f) : 1f - Smoother01((u - 0.42f) / 0.44f);
        float ext = Smoother01((u - 0.36f) / 0.64f);

        bool leftIsKickFoot = wallSide < 0f; // Wall on LEFT -> Left foot kicks off wall, Right knee drives up/away!
        Vector3 hip = new(-wallXSign * (0.04f + 0.22f * ext), hipY - 0.14f * comp + 0.12f * ext, 0.06f * ext);

        float trunkPitch = (16f * comp + 8f * ext) * Deg;
        float trunkRoll = -wallXSign * (24f * comp + 36f * ext) * Deg;
        float trunkYaw = -wallXSign * 26f * ext * Deg;
        float spPitch = 10f * comp * Deg;
        float chPitch = 6f * comp * Deg;
        float neckPitch = -14f * Deg;

        // Kick foot stays firmly pinned on the wall plane extending straight into plantarflexed toe-off!
        Vector3 kickFoot = new(wallXSign * (wallDist - 0.03f), footY + 0.26f - 0.14f * ext, 0.06f - 0.14f * ext);
        // Opposite lead leg drives knee explosively UP & AWAY from wall!
        Vector3 driveFoot = new(-wallXSign * (hipX + 0.18f * ext), footY + 0.16f + 0.38f * ext, 0.12f + 0.28f * ext);

        float kickAnkle = (-12f * comp + 30f * ext) * Deg;
        float driveAnkle = -10f * ext * Deg;

        // Wall-side hand taps/stabilizes lightly during plant then punches up/away; outer arm whips upward!
        Vector3 wallHand = u < 0.50f
            ? new Vector3(wallXSign * (wallDist - 0.04f), hip.Y + 0.32f, 0.24f)
            : hip + new Vector3(-wallXSign * 0.04f, 0.42f * ext, 0.36f * ext);
        Vector3 outerHand = hip + new Vector3(-wallXSign * (shW + 0.22f), 0.10f + 0.48f * ext, 0.24f + 0.22f * ext);

        return new ParametricWallParkourSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = trunkYaw,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftFootChar = leftIsKickFoot ? kickFoot : driveFoot,
            RightFootChar = leftIsKickFoot ? driveFoot : kickFoot,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(-wallXSign * 0.30f + 0.18f, 0.34f, 0.88f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-wallXSign * 0.30f - 0.18f, 0.34f, 0.88f)),
            LeftAnklePitchRad = leftIsKickFoot ? kickAnkle : driveAnkle,
            RightAnklePitchRad = leftIsKickFoot ? driveAnkle : kickAnkle,
            LeftHandChar = leftIsKickFoot ? wallHand : outerHand,
            RightHandChar = leftIsKickFoot ? outerHand : wallHand,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.55f, -0.35f, -0.75f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.55f, -0.35f, -0.75f)),
            LeftFootOnWall = leftIsKickFoot && u < 0.88f,
            RightFootOnWall = !leftIsKickFoot && u < 0.88f,
            LeftHandOnWall = leftIsKickFoot && u < 0.45f,
            RightHandOnWall = !leftIsKickFoot && u < 0.45f,
        };
    }
}

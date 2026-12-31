using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Mode for Stage 5C pure-procedural truss climbing, force clinging, and automatic slip/flail recovery.</summary>
public enum TrussAnimMode : byte
{
    None = 0,
    /// <summary>Low-profile crawling/threading inside a 3D steel truss using elbows, knees, hands, and feet.</summary>
    TrussInteriorCrawl = 1,
    /// <summary>Hanging under a horizontal truss chord with knees/ankles hooked over the beam (sloth crawl).</summary>
    UnderBeamSloth = 2,
    /// <summary>Holding onto a bar/ledge/truss while external wind/blast/ship-acceleration pulls the body sideways/back.</summary>
    ExternalForceCling = 3,
    /// <summary>Automatic reflexive flail-to-catch after a failed Climb roll slips purchase.</summary>
    SlipFlailToCatch = 4,
}

/// <summary>Inputs to the Stage 5C procedural truss-crawl, force-cling, and slip-flail pose solver.</summary>
public struct ParametricTrussFlailInput
{
    public TrussAnimMode Mode;
    /// <summary>Continuous travel cycle (0..1) for TrussInteriorCrawl / UnderBeamSloth, or 0..1 progress for SlipFlailToCatch.</summary>
    public float Phase;
    /// <summary>External load force vector in character space (in units of body weight g: e.g. (0, -1, -1.6) = 1.6G backward wind/ship thrust).</summary>
    public Vector3 ExternalForceG;
    /// <summary>0..1 current grip load ratio (triggers muscle tension &amp; strain micro-tremor above 0.70).</summary>
    public float LoadRatio;
    /// <summary>Time (s) for high-frequency strain tremor &amp; flail oscillation.</summary>
    public float Time;
    /// <summary>Direction in character space toward nearest catchable truss bar/ledge during SlipFlailToCatch.</summary>
    public Vector3 FlailTargetChar;

    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>
/// Pure-procedural Stage 5C pose sample supporting BOTH distal (hands/feet) AND explicit proximal (elbows/knees)
/// contacts inside 3D trusses, plus 3D pendulum force streaming and reflexive flail-to-catch!
/// </summary>
public struct ParametricTrussFlailSample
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

    public Vector3 LeftHandChar;
    public Vector3 RightHandChar;
    public Vector3 LeftElbowChar;
    public Vector3 RightElbowChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;

    public Vector3 LeftFootChar;
    public Vector3 RightFootChar;
    public Vector3 LeftKneeChar;
    public Vector3 RightKneeChar;
    public Vector3 LeftKneePoleChar;
    public Vector3 RightKneePoleChar;

    /// <summary>When true, elbows/knees are explicit structural contact anchors on truss chords (not just pole hints!).</summary>
    public bool UseExplicitElbowsAndKnees;
    public bool LeftHandLocked;
    public bool RightHandLocked;
    public bool LeftFootLocked;
    public bool RightFootLocked;
}

/// <summary>
/// Stage 5C Pure-Procedural Solver for:
/// <list type="bullet">
/// <item><b>Truss-Interior Crawling</b>: threading through 3D steel trusses with elbows &amp; knees bracing lower chords while hands pull diagonal gussets.</item>
/// <item><b>Under-Beam Sloth Traverse</b>: hooking knees/ankles over overhead chords to relieve forearm fatigue.</item>
/// <item><b>External-Force Clinging</b>: streaming torso &amp; legs along effective force vector (gravity - shipAccel + wind) with locked tensioned arms and strain tremor.</item>
/// <item><b>Automatic Slip &amp; Flail-to-Catch</b>: sudden slip drop -&gt; visuomotor reach-to-catch flail toward nearest truss hold -&gt; shock-catch stretch!</item>
/// </list>
/// </summary>
public static class ParametricTrussAndFlailModel
{
    private const float Deg = MathF.PI / 180f;

    public static ParametricTrussFlailSample Evaluate(in ParametricTrussFlailInput input)
    {
        if (input.Mode == TrussAnimMode.None) return default;

        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;

        return input.Mode switch
        {
            TrussAnimMode.TrussInteriorCrawl => EvaluateTrussInteriorCrawl(input.Phase, footY, hipX, shW),
            TrussAnimMode.UnderBeamSloth => EvaluateUnderBeamSloth(input.Phase, hipX, hipY, shW),
            TrussAnimMode.ExternalForceCling => EvaluateExternalForceCling(input.ExternalForceG, input.LoadRatio, input.Time, hipX, hipY, shW),
            _ => EvaluateSlipFlailToCatch(input.Phase, input.Time, input.FlailTargetChar, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Truss-Interior Crawling (Low-Profile 0.52m Threading Using Explicit Elbows & Knees on Steel Chords!)
    // =========================================================================================================

    private static ParametricTrussFlailSample EvaluateTrussInteriorCrawl(float phase, float footY, float hipX, float shW)
    {
        float p = phase - MathF.Floor(phase);
        float thL = p * MathF.Tau;
        float thR = (p + 0.5f) * MathF.Tau;

        // Low-profile horizontal crawl inside truss bay (~0.36m pelvis height on lower girder chords!)
        float swayX = MathF.Sin(thL) * 0.045f;
        Vector3 hip = new(swayX, 0.36f + MathF.Abs(MathF.Cos(thL)) * 0.025f, -0.06f);
        float trunkPitch = 82f * Deg;
        float trunkYaw = MathF.Sin(thL) * 11f * Deg;
        float trunkRoll = MathF.Sin(thL) * 8f * Deg;
        float spPitch = -8f * Deg;
        float chPitch = -10f * Deg;
        float neckPitch = -56f * Deg; // Eyes scanning diagonal struts ahead!

        // Explicit ELBOW contacts bracing on lower chord (~Y=0.14) while HANDS reach UP/OUT to grip diagonal truss gussets (~Y=0.44)!
        float armStrideL = MathF.Sin(thR);
        float armStrideR = MathF.Sin(thL);
        Vector3 elbowL = new(shW + 0.08f, 0.14f + MathF.Max(0f, armStrideL) * 0.10f, 0.44f + armStrideL * 0.18f);
        Vector3 elbowR = new(-(shW + 0.08f), 0.14f + MathF.Max(0f, armStrideR) * 0.10f, 0.44f + armStrideR * 0.18f);
        Vector3 handL = new(shW + 0.16f, 0.36f + MathF.Max(0f, armStrideL) * 0.18f, 0.68f + armStrideL * 0.20f);
        Vector3 handR = new(-(shW + 0.16f), 0.36f + MathF.Max(0f, armStrideR) * 0.18f, 0.68f + armStrideR * 0.20f);

        // Explicit KNEE contacts driving along lower girder rails while feet hook behind struts for push-off!
        float legStrideL = MathF.Sin(thL);
        float legStrideR = MathF.Sin(thR);
        Vector3 kneeL = new(hipX + 0.09f, 0.12f + MathF.Max(0f, legStrideL) * 0.08f, -0.14f + legStrideL * 0.22f);
        Vector3 kneeR = new(-(hipX + 0.09f), 0.12f + MathF.Max(0f, legStrideR) * 0.08f, -0.14f + legStrideR * 0.22f);
        Vector3 footL = new(hipX + 0.06f, footY + 0.04f, -0.52f + legStrideL * 0.20f);
        Vector3 footR = new(-(hipX + 0.06f), footY + 0.04f, -0.52f + legStrideR * 0.20f);

        return new ParametricTrussFlailSample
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
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowChar = elbowL,
            RightElbowChar = elbowR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.65f, -0.60f, -0.45f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.65f, -0.60f, -0.45f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneeChar = kneeL,
            RightKneeChar = kneeR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.45f, -0.75f, 0.45f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.45f, -0.75f, 0.45f)),
            UseExplicitElbowsAndKnees = true,
            LeftHandLocked = armStrideL <= 0.15f,
            RightHandLocked = armStrideR <= 0.15f,
            LeftFootLocked = legStrideL <= 0.15f,
            RightFootLocked = legStrideR <= 0.15f,
        };
    }

    // =========================================================================================================
    // 2. Under-Beam Sloth Traverse (Inverted hang with HANDS gripping overhead beam + KNEES/ANKLES hooked over!)
    // =========================================================================================================

    private static ParametricTrussFlailSample EvaluateUnderBeamSloth(float phase, float hipX, float hipY, float shW)
    {
        float p = phase - MathF.Floor(phase);
        float thL = p * MathF.Tau;
        float thR = (p + 0.5f) * MathF.Tau;

        // Overhead girder chord sits along +Z at Y = hipY + 0.72m! Torso hangs nearly supine/horizontal underneath it.
        float beamY = hipY + 0.72f;
        Vector3 hip = new(MathF.Sin(thL) * 0.04f, hipY + 0.10f, -0.10f);
        float trunkPitch = -74f * Deg; // Supine facing up toward the overhead beam!
        float trunkRoll = MathF.Sin(thL) * 10f * Deg;
        float spPitch = 14f * Deg;
        float chPitch = 12f * Deg;
        float neckPitch = 36f * Deg; // Looking forward along the beam!

        // Alternating hand reach forward along the overhead chord
        Vector3 handL = new(0.06f, beamY, 0.46f + MathF.Sin(thR) * 0.24f);
        Vector3 handR = new(-0.06f, beamY, 0.46f + MathF.Sin(thL) * 0.24f);
        Vector3 elbowL = new(shW + 0.08f, beamY - 0.30f, 0.34f + MathF.Sin(thR) * 0.14f);
        Vector3 elbowR = new(-(shW + 0.08f), beamY - 0.30f, 0.34f + MathF.Sin(thL) * 0.14f);

        // Knees & ankles hooked cleanly OVER the overhead chord (ProximalBrace: slashes forearm fatigue!)
        Vector3 kneeL = new(hipX + 0.04f, beamY + 0.06f, -0.44f + MathF.Sin(thL) * 0.22f);
        Vector3 kneeR = new(-(hipX + 0.04f), beamY + 0.06f, -0.44f + MathF.Sin(thR) * 0.22f);
        Vector3 footL = new(-0.04f, beamY + 0.02f, -0.62f + MathF.Sin(thL) * 0.22f);
        Vector3 footR = new(0.04f, beamY + 0.02f, -0.62f + MathF.Sin(thR) * 0.22f);

        return new ParametricTrussFlailSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = 0f,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowChar = elbowL,
            RightElbowChar = elbowR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.55f, -0.78f, 0.28f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.55f, -0.78f, 0.28f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneeChar = kneeL,
            RightKneeChar = kneeR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.35f, 0.85f, -0.35f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.35f, 0.85f, -0.35f)),
            UseExplicitElbowsAndKnees = true,
            LeftHandLocked = MathF.Cos(thR) >= 0f,
            RightHandLocked = MathF.Cos(thL) >= 0f,
            LeftFootLocked = MathF.Cos(thL) >= 0f,
            RightFootLocked = MathF.Cos(thR) >= 0f,
        };
    }

    // =========================================================================================================
    // 3. External-Force Cling (Holding Onto Bar/Truss While Wind / Blast / Ship Acceleration Pulls You Off!)
    // =========================================================================================================

    private static ParametricTrussFlailSample EvaluateExternalForceCling(
        Vector3 forceG, float loadRatio, float time, float hipX, float hipY, float shW)
    {
        // Default to 1g straight down if zero; strong horizontal wind/ship thrust streams body visibly along forceG!
        Vector3 f = forceG.LengthSquared() > 0.04f ? forceG : -Vector3.UnitY;
        Vector3 dir = Vector3.Normalize(f); // Effective "down" direction the body streams toward!
        float strain = Math.Clamp((loadRatio - 0.65f) / 0.40f, 0f, 1f);
        // Subtle neuromuscular forearm/shoulder micro-tremor when gripping near physiological failure (>70% capacity)!
        float tremor = strain * 0.014f * MathF.Sin(time * 52f);

        // Anchor bar sits in front/overhead at (0, hipY + 0.90, 0.28)
        Vector3 anchor = new(0f, hipY + 0.90f, 0.28f);
        // Pelvis streams ~0.95m along dir away from the pinned hands!
        Vector3 hip = anchor + dir * 0.95f + new Vector3(tremor, 0f, 0f);

        // Compute pitch & roll aligning spine along -dir (from pelvis up toward hands!)
        float streamPitch = MathF.Atan2(-dir.Z, -dir.Y);
        float streamRoll = MathF.Atan2(dir.X, MathF.Sqrt(dir.Y * dir.Y + dir.Z * dir.Z));
        streamPitch = Math.Clamp(streamPitch, -1.35f, 1.35f);
        streamRoll = Math.Clamp(streamRoll, -1.25f, 1.25f);

        // Hands stay locked tight on the anchor bar (arms stretched straight in full tension!)
        Vector3 handL = anchor + new Vector3(shW + 0.04f, 0f, 0f);
        Vector3 handR = anchor + new Vector3(-(shW + 0.04f), 0f, 0f);

        // Legs flutter/whip dynamically downstream along `dir` with aerodynamic wind/G-force turbulence!
        float whipL = MathF.Sin(time * 9.5f) * (0.08f + 0.14f * strain);
        float whipR = MathF.Sin(time * 9.5f + 2.1f) * (0.08f + 0.14f * strain);
        Vector3 footL = hip + dir * 0.86f + new Vector3(hipX + 0.06f + whipL, 0.04f * strain, whipR * 0.6f);
        Vector3 footR = hip + dir * 0.84f + new Vector3(-(hipX + 0.06f) + whipR, -0.04f * strain, whipL * 0.6f);

        return new ParametricTrussFlailSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = streamPitch,
            TrunkYawRad = 0f,
            TrunkRollRad = streamRoll,
            SpinePitchRad = 6f * Deg * strain,
            ChestPitchRad = 4f * Deg * strain,
            NeckPitchRad = -streamPitch * 0.45f,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.45f, -0.35f, 0.82f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.45f, -0.35f, 0.82f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.18f, 0.35f, 0.92f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.18f, 0.35f, 0.92f)),
            UseExplicitElbowsAndKnees = false,
            LeftHandLocked = true,
            RightHandLocked = true,
            LeftFootLocked = false,
            RightFootLocked = false,
        };
    }

    // =========================================================================================================
    // 4. Pure-Automatic Slip & Reflexive Flail-to-Catch (Drop -> Desperate Reach Sweep -> Shock Catch Stretch!)
    // =========================================================================================================

    private static ParametricTrussFlailSample EvaluateSlipFlailToCatch(
        float phase, float time, Vector3 targetChar, float footY, float hipX, float hipY, float shW)
    {
        float u = Math.Clamp(phase, 0f, 1f);
        // 0.00..0.32: sudden slip drop & startle recoil; 0.32..0.75: frantic arm reach/flail toward target; 0.75..1.00: shock catch!
        bool catching = u >= 0.78f;
        float flailOsc = MathF.Sin(time * 18f);

        Vector3 hip = new(flailOsc * 0.06f * (1f - (catching ? 0.8f : 0f)), hipY - 0.12f * MathF.Sin(u * MathF.PI), -0.08f);
        float trunkPitch = (-14f * (1f - u) + 10f * u) * Deg;
        float trunkRoll = flailOsc * 14f * (catching ? 0.25f : 1f) * Deg;
        float spPitch = -10f * Deg;
        float chPitch = -6f * Deg;
        float neckPitch = -28f * Deg; // Eyes desperately locked UP on the missed/catching hold!

        Vector3 reachPt = targetChar.LengthSquared() > 0.04f
            ? targetChar
            : new Vector3(0f, hip.Y + 0.95f, 0.38f);

        // Dominant arm lunges straight for the nearest reachable truss bar/ledge; off-hand windmills for balance/backup grab!
        Vector3 handL = catching
            ? reachPt + new Vector3(shW * 0.7f, 0f, 0f)
            : Vector3.Lerp(hip + new Vector3(shW + 0.24f, 0.45f, 0.25f), reachPt + new Vector3(0.08f, 0.06f * flailOsc, 0f), Math.Clamp(u / 0.75f, 0f, 1f));
        Vector3 handR = catching
            ? reachPt + new Vector3(-shW * 0.7f, -0.04f, 0f)
            : hip + new Vector3(-(shW + 0.30f), 0.38f - 0.22f * flailOsc, 0.20f + 0.18f * MathF.Cos(time * 18f));

        // Legs kick frantically searching for foothold purchase!
        float kick = MathF.Sin(time * 16f);
        Vector3 footL = new(hipX + 0.10f, footY + 0.22f + 0.16f * kick, 0.18f * kick);
        Vector3 footR = new(-(hipX + 0.10f), footY + 0.22f - 0.16f * kick, -0.18f * kick);

        return new ParametricTrussFlailSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = flailOsc * 12f * Deg,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.55f, -0.35f, -0.75f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.55f, -0.35f, -0.75f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.20f, 0.35f, 0.91f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.20f, 0.35f, 0.91f)),
            UseExplicitElbowsAndKnees = false,
            LeftHandLocked = catching,
            RightHandLocked = catching,
            LeftFootLocked = false,
            RightFootLocked = false,
        };
    }
}

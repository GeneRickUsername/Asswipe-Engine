using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the research-backed biomechanical jumping model (Stage 4).</summary>
public struct ParametricJumpInput
{
    public JumpPhase Phase;
    /// <summary>Elapsed seconds inside <see cref="Phase"/>.</summary>
    public float PhaseTime;
    /// <summary>Total ground-locked takeoff duration (s).</summary>
    public float TakeoffDuration;
    /// <summary>Live vertical velocity along up (m/s): positive rising, ~0 apex, negative descending.</summary>
    public float VerticalVelocity;
    /// <summary>Live horizontal ground speed (m/s).</summary>
    public float HorizontalSpeed;
    /// <summary>Horizontal speed captured at takeoff (0 = bilateral vertical CMJ, RunSpeed = asymmetric running long jump).</summary>
    public float TakeoffSpeed;
    /// <summary>Downward impact speed captured on landing touchdown (m/s).</summary>
    public float ImpactSpeed;
    /// <summary>+1 = left foot takeoff / right lead knee drive; -1 = right foot takeoff / left lead knee drive.</summary>
    public float Mirror;
    public ProceduralMotionConfigComponent? Config;

    // Measured skeleton dimensions (m)
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float LegLength;
    public float ShoulderHalfWidth;
}

/// <summary>
/// Pure-procedural Stage 4 jumping sample grounded in:
/// <list type="bullet">
/// <item>Bobbert &amp; van Ingen Schenau (1988) &amp; Lees et al. (2004): Countermovement Jump (CMJ) proximal-to-distal
/// hip -&gt; knee -&gt; ankle triple extension + upward arm-swing impulse.</item>
/// <item>Lees, Graham-Smith &amp; Fowler (1994, 2005): speed-adaptive running long-jump single-leg plant &amp; lead-knee drive.</item>
/// <item>Shock-absorbing landing biomechanics: forefoot pre-tension followed by eccentric ankle/knee/hip flexion.</item>
/// </list>
/// </summary>
public struct ParametricJumpSample
{
    public bool Active;
    public float BlendWeight;
    public float RunJumpRatio;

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
    public float LeftAnklePitchRad;   // Positive = plantarflexion (toe-off / forefoot reach); Negative = dorsiflexion (gather / landing)
    public float RightAnklePitchRad;

    public Vector3 LeftHandChar;
    public Vector3 RightHandChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;

    /// <summary>True when left/right foot locks to the ground in world/treadmill space (Takeoff extension &amp; Landing absorption).</summary>
    public bool LeftFootLocked;
    public bool RightFootLocked;
    public bool Airborne;
}

public static class ParametricJumpModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smooth01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    public static ParametricJumpSample Evaluate(in ParametricJumpInput input)
    {
        if (input.Phase == JumpPhase.None) return default;

        var cfg = input.Config ?? ProceduralMotionConfigComponent.Default;
        float s = input.Mirror < 0f ? -1f : 1f; // +1 left takeoff foot / right lead knee; -1 mirrored
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;

        float refSpd = MathF.Max(input.TakeoffSpeed, input.HorizontalSpeed);
        float runW = Math.Clamp((refSpd - 1.4f) / 3.8f, 0f, 1f); // 0 = bilateral vertical CMJ, 1 = asymmetric running long jump!

        float gatherDrop = Math.Clamp(cfg.JumpGatherDropY > 0.04f ? cfg.JumpGatherDropY : 0.22f, 0.06f, 0.45f);
        float armSwingDeg = Math.Clamp(cfg.JumpArmSwingDeg > 30f ? cfg.JumpArmSwingDeg : 115f, 40f, 155f);
        float kneeDriveH = Math.Clamp(cfg.JumpRunKneeDrive > 0.05f ? cfg.JumpRunKneeDrive : 0.36f, 0.10f, 0.58f);
        float landDur = Math.Clamp(cfg.JumpLandingDuration > 0.05f ? cfg.JumpLandingDuration : 0.22f, 0.10f, 0.50f);

        return input.Phase switch
        {
            JumpPhase.Takeoff => EvaluateTakeoff(input.PhaseTime, MathF.Max(0.03f, input.TakeoffDuration), s, runW, gatherDrop, armSwingDeg, kneeDriveH, footY, hipX, hipY, shW),
            JumpPhase.Landing => EvaluateLanding(input.PhaseTime, landDur, input.ImpactSpeed, input.HorizontalSpeed, s, footY, hipX, hipY, shW),
            _ => EvaluateAirborne(input.VerticalVelocity, input.HorizontalSpeed, s, runW, armSwingDeg, kneeDriveH, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Takeoff: Countermovement Gather -> Proximal-to-Distal Triple Extension (Bobbert 1988; Lees 2004)
    // =========================================================================================================

    private static ParametricJumpSample EvaluateTakeoff(
        float phaseTime, float dur, float s, float runW,
        float gatherDrop, float armSwingDeg, float kneeDriveH,
        float footY, float hipX, float hipY, float shW)
    {
        float u = Math.Clamp(phaseTime / dur, 0f, 1f);
        // 0.00..0.46: countermovement dip; 0.46..1.00: proximal-to-distal extension (Hip -> Knee -> Ankle!)
        float gather = u < 0.46f ? Smoother01(u / 0.46f) : 1f - Smoother01((u - 0.46f) / 0.34f);
        float eHip = Smoother01((u - 0.42f) / 0.44f);
        float eKnee = Smoother01((u - 0.52f) / 0.40f);
        float eAnkle = Smoother01((u - 0.64f) / 0.36f); // Ankle plantarflexion fires LAST for peak toe-off impulse!

        float dip = gatherDrop * (1f - 0.35f * runW) * gather;
        float extLift = (0.05f * eHip + 0.045f * eKnee + 0.035f * eAnkle); // Tall full-body extension at liftoff!
        float hipZ = -0.09f * gather * (1f - 0.5f * runW) + (0.05f + 0.14f * runW) * eHip;
        Vector3 hip = new(0f, hipY - dip + extLift, hipZ);

        // Trunk pitches forward during countermovement dip, then uncoils upright (vertical) or leans forward (running long jump)
        float trunkPitch = ((22f * (1f - 0.25f * runW)) * gather + float.Lerp(-4f, 15f, runW) * eHip) * Deg;
        float trunkYaw = -s * 12f * runW * eHip * Deg;
        float spPitch = (12f * gather - 4f * eHip * (1f - runW)) * Deg;
        float chPitch = (8f * gather - 4f * eHip * (1f - runW)) * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.78f;

        // Feet:
        // - Vertical CMJ (runW ~ 0): BOTH feet lock side-by-side on the floor and plantarflex together at toe-off!
        // - Running Long Jump (runW ~ 1): takeoff foot (+s) locks behind extending straight, while free lead foot (-s)
        //   already begins driving knee forward-up for upward momentum transfer (Lees & Graham-Smith 1994)!
        Vector3 takeoffFoot = new(s * hipX, footY, -(0.04f + 0.26f * runW * eKnee));
        float leadLift = runW * kneeDriveH * 0.65f * eKnee;
        Vector3 freeFoot = new(-s * hipX, footY + leadLift, float.Lerp(-0.02f, 0.30f * runW, eKnee));

        float takeoffAnkle = (-14f * gather + 32f * eAnkle) * Deg;
        float freeAnkle = (-14f * gather + float.Lerp(32f, -12f, runW) * eAnkle) * Deg;

        // Arm swing (Lees et al. 2004): swings BACK during countermovement, then whips forcefully UPWARD during propulsion!
        float swingBack = -34f * gather;
        float swingUp = armSwingDeg * eHip;
        float armAngleTakeoff = (swingBack + swingUp * float.Lerp(1f, 0.45f, runW)) * Deg; // Contralateral punch when running
        float armAngleFree = (swingBack + swingUp) * Deg;

        Vector3 takeoffHand = ArmTargetFromPitch(hip, s, shW, armAngleTakeoff, 0.56f, 0.08f * eHip);
        Vector3 freeHand = ArmTargetFromPitch(hip, -s, shW, armAngleFree, 0.56f, 0.08f * eHip);

        bool bilateral = runW < 0.38f;
        return BuildSample(
            1f, runW, hip, trunkPitch, trunkYaw, 0f, spPitch, chPitch, neckPitch, s,
            takeoffFoot, freeFoot, takeoffAnkle, freeAnkle, takeoffHand, freeHand,
            takeoffLocked: true, freeLocked: bilateral || u < 0.48f, airborne: false);
    }

    // =========================================================================================================
    // 2. Airborne: Continuous vUp-Driven Ascent -> Apex -> Pre-Touchdown Descent (Zero Apex Pop!)
    // =========================================================================================================

    private static ParametricJumpSample EvaluateAirborne(
        float vUp, float hSpeed, float s, float runW,
        float armSwingDeg, float kneeDriveH,
        float footY, float hipX, float hipY, float shW)
    {
        // Continuous vertical velocity parameterization: +1 rising fast, 0 apex, -1 falling fast
        float vNorm = Math.Clamp(vUp / 5.2f, -1f, 1f);
        float riseW = Smooth01(vNorm);
        float descW = Smooth01(-vNorm);
        float apexW = MathF.Max(0f, 1f - riseW - descW);

        // Pelvis stays centered with subtle athletic tuck lift near apex
        Vector3 hip = new(0f, hipY + 0.03f * riseW - 0.04f * descW, 0.04f * runW * riseW - 0.04f * descW);

        float trunkPitch = (float.Lerp(-4f, 14f, runW) * riseW + float.Lerp(4f, 10f, runW) * apexW + (12f + 6f * runW) * descW) * Deg;
        float trunkYaw = -s * 14f * runW * (riseW + 0.5f * apexW) * Deg;
        float spPitch = (-4f * riseW + 8f * apexW + 12f * descW) * Deg;
        float chPitch = (-3f * riseW + 6f * apexW + 8f * descW) * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.72f + 8f * descW * Deg; // Looks down slightly toward landing spot on descent

        // --- LEGS ---
        // Vertical CMJ (runW = 0): rising tall -> gentle knee tuck at apex -> reach feet forward-down on descent
        Vector3 vertTakeoffFoot = new(s * hipX,
            footY + 0.06f * riseW + 0.24f * apexW + 0.02f * descW,
            -0.06f * riseW - 0.04f * apexW + 0.14f * descW);
        Vector3 vertFreeFoot = new(-s * hipX,
            footY + 0.12f * riseW + 0.28f * apexW + 0.04f * descW,
            0.04f * riseW + 0.06f * apexW + 0.18f * descW);

        // Running Long Jump (runW = 1): explosive asymmetric stride!
        // Takeoff leg (+s) trails straight behind on ascent, then swings forward to prepare for landing!
        // Lead leg (-s) drives knee high forward-up on ascent, then extends down ahead of CoM on descent!
        Vector3 runTakeoffFoot = new(s * hipX,
            footY + 0.18f * riseW + 0.22f * apexW + 0.03f * descW,
            -0.42f * riseW - 0.12f * apexW + 0.22f * descW);
        Vector3 runFreeFoot = new(-s * hipX,
            footY + (kneeDriveH * 0.95f) * riseW + (kneeDriveH * 0.65f) * apexW + 0.06f * descW,
            0.34f * riseW + 0.28f * apexW + 0.28f * descW);

        Vector3 takeoffFoot = Vector3.Lerp(vertTakeoffFoot, runTakeoffFoot, runW);
        Vector3 freeFoot = Vector3.Lerp(vertFreeFoot, runFreeFoot, runW);

        // Forefoot pre-tension (+14° plantarflexion) on descent so forefoot absorbs first impact!
        float takeoffAnkle = (28f * riseW + 6f * apexW + 14f * descW) * Deg;
        float freeAnkle = (float.Lerp(24f, -10f, runW) * riseW + 4f * apexW + 14f * descW) * Deg;

        // --- ARMS ---
        // Ascent: high upward thrust (+armSwingDeg) -> Apex: float wide/chest height -> Descent: spread forward/outward for landing balance!
        float armPitchTakeoff = (float.Lerp(armSwingDeg * 0.90f, armSwingDeg * 0.95f, runW) * riseW + 48f * apexW + 30f * descW) * Deg;
        float armPitchFree = (float.Lerp(armSwingDeg * 0.90f, -16f, runW) * riseW + 34f * apexW + 26f * descW) * Deg;
        float spread = 0.06f * riseW + 0.20f * apexW + 0.24f * descW;

        Vector3 takeoffHand = ArmTargetFromPitch(hip, s, shW, armPitchTakeoff, 0.54f, spread);
        Vector3 freeHand = ArmTargetFromPitch(hip, -s, shW, armPitchFree, 0.54f, spread);

        return BuildSample(
            1f, runW, hip, trunkPitch, trunkYaw, 0f, spPitch, chPitch, neckPitch, s,
            takeoffFoot, freeFoot, takeoffAnkle, freeAnkle, takeoffHand, freeHand,
            takeoffLocked: false, freeLocked: false, airborne: true);
    }

    // =========================================================================================================
    // 3. Landing: Ground-Locked Multi-Joint Shock Absorption (Ankle -> Knee -> Hip Flexion)
    // =========================================================================================================

    private static ParametricJumpSample EvaluateLanding(
        float phaseTime, float landDur, float impactSpeed, float hSpeed, float s,
        float footY, float hipX, float hipY, float shW)
    {
        float u = Math.Clamp(phaseTime / landDur, 0f, 1f);
        float imp01 = Math.Clamp((MathF.Max(1.2f, impactSpeed) - 1.5f) / 7.0f, 0.18f, 1.0f);
        // Fast eccentric absorption (0..0.38) -> smooth elastic rebound (0.38..1.00)
        float comp = u < 0.38f ? Smoother01(u / 0.38f) : 1f - Smoother01((u - 0.38f) / 0.62f);

        // If sprinting out of a light landing, blend landing compression softly so locomotion doesn't stall!
        float moveFade = Math.Clamp((hSpeed - 2.2f) / 3.5f, 0f, 1f);
        float blendW = float.Lerp(1f, 0.45f, moveFade * (1f - 0.5f * imp01));

        float drop = (0.14f + 0.28f * imp01) * comp;
        Vector3 hip = new(0f, MathF.Max(0.42f, hipY - drop), -(0.07f + 0.11f * imp01) * comp);

        // Forward trunk lean + hip flexion shifts shock off the ACL onto the posterior chain!
        float trunkPitch = (10f + 16f * imp01) * comp * Deg;
        float spPitch = (12f + 14f * imp01) * comp * Deg;
        float chPitch = (8f + 10f * imp01) * comp * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.85f;

        // Slightly widened athletic landing stance, locked flat on floor!
        float wide = hipX + (0.04f + 0.05f * imp01) * comp;
        Vector3 footL = new(wide, footY, 0.08f * comp);
        Vector3 footR = new(-wide, footY, -0.04f * comp);
        // Eccentric ankle dorsiflexion absorbing impact
        float ankle = -(12f + 10f * imp01) * comp * Deg;

        // Arms swing forward & outward to counterbalance rearward hips during shock absorption!
        Vector3 handL = hip + new Vector3(shW + 0.18f * comp, -0.06f * (1f - comp) + 0.06f * comp, 0.34f * comp);
        Vector3 handR = hip + new Vector3(-(shW + 0.18f * comp), -0.06f * (1f - comp) + 0.06f * comp, 0.34f * comp);

        return BuildSample(
            blendW, 0f, hip, trunkPitch, 0f, 0f, spPitch, chPitch, neckPitch, sideSign: 1f,
            footL, footR, ankle, ankle, handL, handR,
            takeoffLocked: true, freeLocked: true, airborne: false);
    }

    private static Vector3 ArmTargetFromPitch(Vector3 hip, float side, float shW, float pitchFromDownRad, float reach, float spreadOut)
    {
        Vector3 shoulder = hip + new Vector3(side * shW, 0.46f, 0.02f);
        float y = -MathF.Cos(pitchFromDownRad) * reach;
        float z = MathF.Sin(pitchFromDownRad) * reach;
        return shoulder + new Vector3(side * spreadOut, y, z);
    }

    private static ParametricJumpSample BuildSample(
        float blendW, float runW, Vector3 hip, float tPitch, float tYaw, float tRoll,
        float spPitch, float chPitch, float neckPitch, float sideSign,
        Vector3 takeoffFoot, Vector3 freeFoot, float takeoffAnkle, float freeAnkle,
        Vector3 takeoffHand, Vector3 freeHand, bool takeoffLocked, bool freeLocked, bool airborne)
    {
        Vector3 tkKneePole = Vector3.Normalize(new Vector3(sideSign * 0.14f, 0.28f, 0.94f));
        Vector3 frKneePole = Vector3.Normalize(new Vector3(-sideSign * 0.14f, 0.36f, 0.92f));
        Vector3 tkElbowPole = Vector3.Normalize(new Vector3(sideSign * 0.58f, -0.32f, -0.75f));
        Vector3 frElbowPole = Vector3.Normalize(new Vector3(-sideSign * 0.58f, -0.32f, -0.75f));

        return new ParametricJumpSample
        {
            Active = true,
            BlendWeight = blendW,
            RunJumpRatio = runW,
            HipPosChar = hip,
            TrunkPitchRad = tPitch,
            TrunkYawRad = tYaw,
            TrunkRollRad = tRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftFootChar = sideSign > 0f ? takeoffFoot : freeFoot,
            RightFootChar = sideSign > 0f ? freeFoot : takeoffFoot,
            LeftKneePoleChar = sideSign > 0f ? tkKneePole : frKneePole,
            RightKneePoleChar = sideSign > 0f ? frKneePole : tkKneePole,
            LeftAnklePitchRad = sideSign > 0f ? takeoffAnkle : freeAnkle,
            RightAnklePitchRad = sideSign > 0f ? freeAnkle : takeoffAnkle,
            LeftHandChar = sideSign > 0f ? takeoffHand : freeHand,
            RightHandChar = sideSign > 0f ? freeHand : takeoffHand,
            LeftElbowPoleChar = sideSign > 0f ? tkElbowPole : frElbowPole,
            RightElbowPoleChar = sideSign > 0f ? frElbowPole : tkElbowPole,
            LeftFootLocked = sideSign > 0f ? takeoffLocked : freeLocked,
            RightFootLocked = sideSign > 0f ? freeLocked : takeoffLocked,
            Airborne = airborne,
        };
    }
}

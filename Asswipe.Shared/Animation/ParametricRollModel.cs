using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll -> Gymnast Hand-Push Exit model (Stage 2).</summary>
public struct ParametricRollInput
{
    public float RollAngleDeg;
    /// <summary>0..1 normalized progress through the active subphase (WalkDrive, DiveLeap, HandCatch, or HandPushLeap).</summary>
    public float SubPhase;
    public float RollHeadingRad;
    public RollStyle Style;
    public bool Continues;
    public bool ContinuedFrom;
    public float RollRadius;
    /// <summary>Current horizontal ground speed (m/s). Lower speed yields steeper UP arcs; higher speed yields flatter FORWARD arcs.</summary>
    public float Speed;
    /// <summary>Reference sprint speed (m/s) for normalizing speed responsiveness (defaults to 6.5 m/s).</summary>
    public float MaxSpeed;

    /// <summary>Live-tunable procedural motion parameters (from ProceduralMotionConfigComponent).</summary>
    public ProceduralMotionConfigComponent? Config;

    /// <summary>Measured skeleton dimensions (m) for accurate ground-contact &amp; leap geometry.</summary>
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float LegLength;
    public float TorsoLength;
    public float ArmLength;
    public float ShoulderHalfWidth;

    /// <summary>Optional pre-smoothed continuous phase weights.</summary>
    public bool UseSmoothedWeights;
    public float SmoothDiveW;
    public float SmoothCatchW;
    public float SmoothTuckW;
    public float SmoothPushLeapW;
    public float SmoothStandW;
}

/// <summary>Pelvis-local limb pose + anatomical pole for one limb during a roll.</summary>
public readonly record struct RollLimbPose(
    Vector3 MidTarget,
    Vector3 EndTarget,
    Vector3 PoleDir);

/// <summary>
/// Research-backed Parkour Dive-Roll &amp; Gymnast Hand-Push Leap output (Stage 2 — zero baked keyframes).
/// References: Puddle &amp; Maulder (2013) parkour diagonal shoulder roll &amp; impact dissipation;
/// Takei / Yeadon / Knoll gymnastics handspring blocking repulsion &amp; parabolic post-flight trajectory.
/// </summary>
public struct ParametricRollSample
{
    public float BlendWeight;
    public float HorizontalFactor;
    public Vector3 SpinAxis;
    public float SpinAngleRad;
    public float TargetComHeight;
    public float DiagonalLeadYawRad;
    public float DiagonalLeadRollRad;

    public float DiveWeight;
    public float CatchWeight;
    public float TuckWeight;
    public float PushLeapWeight;
    public float StandWeight;

    /// <summary>0 = pelvis-local tucked roll; 1 = effector-driven DiveLeap / HandCatch / HandPushLeap.</summary>
    public float EffectorDrivenBlend;

    // Character-space effectors (for FABRIK floor planting & live overlay telemetry)
    public Vector3 HipPosChar;
    public Quaternion HipRotChar;
    public Vector3 HeadTargetChar;
    public float HeadWorldPitchRad;
    public Vector3 LeftHandTargetChar;
    public Vector3 RightHandTargetChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;
    public Vector3 LeftFootTargetChar;
    public Vector3 RightFootTargetChar;
    public Vector3 LeftKneePoleChar;
    public Vector3 RightKneePoleChar;
    public bool HandsPlanted;
    public bool FeetPlanted;
    public bool Airborne;
    /// <summary>True during DiveLeap takeoff leg-drive: feet lock to world/treadmill ground anchors while legs extend to transfer force!</summary>
    public bool FootPushOffLock;
    /// <summary>True during HandCatch and HandPushLeap blocking repulsion: hands lock to world/treadmill ground anchors while arms cushion/extend!</summary>
    public bool HandGroundLock;
    /// <summary>Normalized 0..1 approach speed ratio used to tilt entry/launch trajectories between UP (0) and FORWARD (1).</summary>
    public float SpeedRatio;
    /// <summary>Effective launch/entry elevation angle (rad) — higher (more vertical) at low speed, shallower (more forward) at high speed.</summary>
    public float LaunchElevationRad;

    // Pre-spin spine & head-safe neck shaping
    public float SpinePitchRad;
    public float ChestPitchRad;
    public float SpineRollRad;
    public float NeckPitchRad;
    public float NeckYawRad;
    public float NeckRollRad;

    // Pelvis-local limb targets (100% smooth C1 blend across all 360° roll headings!)
    public RollLimbPose LeftArm;
    public RollLimbPose RightArm;
    public RollLimbPose LeftLeg;
    public RollLimbPose RightLeg;
}

public static class ParametricRollModel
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

    public static (float Dive, float Catch, float Tuck, float PushLeap, float Stand) TargetWeights(in ParametricRollInput input)
    {
        float deg = Math.Clamp(float.IsFinite(input.RollAngleDeg) ? input.RollAngleDeg : 0f, 0f, 360f);
        switch (input.Style)
        {
            case RollStyle.WalkDrive:
                return (0f, 0f, 0f, 0f, 0f);
            case RollStyle.DiveLeap:
                return (1f, 0f, 0f, 0f, 0f);
            case RollStyle.HandCatch:
                return (0f, 1f, 0f, 0f, 0f);
            case RollStyle.HandPushLeap:
                return (0f, 0f, 0f, 1f, 0f);
            case RollStyle.Tucked:
            default:
                float standW = input.Continues ? 0f : Smooth01((deg - 260f) / 80f);
                return (0f, 0f, 1f - standW, 0f, standW);
        }
    }

    public static ParametricRollSample Evaluate(in ParametricRollInput input)
    {
        var cfg = input.Config ?? ProceduralMotionConfigComponent.Default;
        float deg = Math.Clamp(float.IsFinite(input.RollAngleDeg) ? input.RollAngleDeg : 0f, 0f, 360f);
        float subU = Math.Clamp(float.IsFinite(input.SubPhase) ? input.SubPhase : 0f, 0f, 1f);
        float heading = float.IsFinite(input.RollHeadingRad) ? input.RollHeadingRad : 0f;
        float radius = Math.Clamp(input.RollRadius > 0.1f ? input.RollRadius : 0.45f, 0.34f, 0.56f);

        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float legLen = input.LegLength > 0.40f ? input.LegLength : 0.86f;
        float torsoLen = input.TorsoLength > 0.25f ? input.TorsoLength : 0.50f;
        float armLen = input.ArmLength > 0.30f ? input.ArmLength : 0.58f;
        float shWidth = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;

        // During WalkDrive, normal ground locomotion owns the feet & gait completely until the DiveLeap launches!
        if (input.Style == RollStyle.WalkDrive)
        {
            return new ParametricRollSample
            {
                BlendWeight = 0f,
                SpinAxis = Vector3.UnitX,
                TargetComHeight = hipY,
                HipPosChar = new Vector3(0f, hipY, 0f),
                HipRotChar = Quaternion.Identity,
                FeetPlanted = true,
            };
        }

        // ------------------------------------------------------------------ Smooth 360° Trigonometric Basis (ZERO sign jumps!)
        float hx = MathF.Sin(heading);
        float hz = MathF.Cos(heading);
        float wSide = hx * hx;
        float wFwd = MathF.Max(0f, hz); wFwd *= wFwd;
        float wBack = MathF.Max(0f, -hz); wBack *= wBack;

        Vector3 rollDir = new(hx, 0f, hz);
        Vector3 spinAxis = Vector3.Cross(Vector3.UnitY, rollDir);
        spinAxis = spinAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(spinAxis) : Vector3.UnitX;
        Vector3 sideAxis = Vector3.UnitX;

        // Smooth off-axis head clearance factor in [-1, +1] (zero MathF.Sign discontinuity!)
        float smoothHeadSide = MathF.Tanh(-hx * 2.6f + 0.95f * (1f - wSide));

        var (rawDive, rawCatch, rawTuck, rawPush, rawStand) = TargetWeights(in input);
        float diveW = input.UseSmoothedWeights ? Math.Clamp(input.SmoothDiveW, 0f, 1f) : rawDive;
        float catchW = input.UseSmoothedWeights ? Math.Clamp(input.SmoothCatchW, 0f, 1f) : rawCatch;
        float tuckW = input.UseSmoothedWeights ? Math.Clamp(input.SmoothTuckW, 0f, 1f) : rawTuck;
        float pushW = input.UseSmoothedWeights ? Math.Clamp(input.SmoothPushLeapW, 0f, 1f) : rawPush;
        float standW = input.UseSmoothedWeights ? Math.Clamp(input.SmoothStandW, 0f, 1f) : rawStand;

        float totalW = MathF.Max(1e-4f, diveW + catchW + tuckW + pushW + standW);
        float nDive = diveW / totalW;
        float nCatch = catchW / totalW;
        float nTuck = tuckW / totalW;
        float nPush = pushW / totalW;
        float nStand = standW / totalW;

        float divePitchBase = Math.Clamp(cfg.DiveLeapPitchDeg > 15f ? cfg.DiveLeapPitchDeg : 60f, 25f, 85f);
        float diveHeightBase = Math.Clamp(cfg.DiveLeapHeight >= 0f ? cfg.DiveLeapHeight : 0.26f, 0.04f, 0.85f);
        float pushOffFrac = Math.Clamp(cfg.DivePushOffFraction > 0.05f ? cfg.DivePushOffFraction : 0.34f, 0.14f, 0.55f);
        float angleStrength = Math.Clamp(cfg.SpeedAngleStrength >= 0f ? cfg.SpeedAngleStrength : 1.0f, 0f, 2.0f);

        // Speed-responsive ballistics: low speed = steeper UP trajectory; high speed = flatter, longer FORWARD trajectory!
        float refLow = MathF.Max(1.2f, cfg.DiveLeapMinSpeed * 0.72f);
        float refHigh = MathF.Max(refLow + 2.0f, input.MaxSpeed > 1f ? input.MaxSpeed : 6.5f);
        float rawSpeed = input.Speed > 0.01f ? input.Speed : 3.6f;
        float speedRatio = Math.Clamp((rawSpeed - refLow) / (refHigh - refLow), 0f, 1f);
        float speedTilt = (speedRatio - 0.42f) * angleStrength; // < 0 at slow walk (UP), > 0 at sprint (FORWARD)

        float divePitchDeg = Math.Clamp(divePitchBase + speedTilt * 26f, 30f, 82f);
        float diveHeight = Math.Clamp(diveHeightBase * Math.Clamp(1.0f - speedTilt * 0.78f, 0.38f, 1.85f), 0.06f, 0.95f);
        float diveLaunchElevDeg = Math.Clamp(44f - speedTilt * 36f, 16f, 74f); // ~60° UP at slow walk -> ~23° FORWARD at sprint!
        float catchReachZ = Math.Clamp(0.54f + speedTilt * 0.34f, 0.32f, 0.82f);

        float tuckComBase = Math.Clamp(cfg.RollComHeight > 0.25f ? cfg.RollComHeight : MathF.Max(0.40f, radius * 0.92f), 0.38f, 0.65f);
        // Slightly tighter compact tuck at high sprint speeds for faster angular momentum
        float tuckComY = Math.Clamp(tuckComBase - 0.025f * speedRatio, 0.36f, 0.65f);
        float headTuckDeg = Math.Clamp(cfg.RollHeadTuckPitchDeg > 5f ? cfg.RollHeadTuckPitchDeg : 48f, 10f, 75f);
        float headYawDeg = Math.Clamp(cfg.RollHeadSafeYawDeg >= 0f ? cfg.RollHeadSafeYawDeg : 38f, 0f, 65f);
        float diagYawCfg = Math.Clamp(cfg.RollDiagonalYawDeg >= 0f ? cfg.RollDiagonalYawDeg : 18f, 0f, 45f);
        float pushJumpBase = Math.Clamp(cfg.HandPushJumpHeight >= 0f ? cfg.HandPushJumpHeight : 0.46f, 0.12f, 1.2f);
        float pushJumpH = Math.Clamp(pushJumpBase * Math.Clamp(1.0f - speedTilt * 0.68f, 0.42f, 1.75f), 0.14f, 1.25f);
        float pushLaunchElevDeg = Math.Clamp(54f - speedTilt * 34f, 24f, 78f); // ~68° UP at slow speed -> ~34° FORWARD at sprint!
        float blockDur = MathF.Max(0.06f, cfg.HandPushBlockDuration > 0.01f ? cfg.HandPushBlockDuration : 0.14f);
        float flightDur = MathF.Max(0.14f, cfg.HandPushFlightDuration > 0.01f ? cfg.HandPushFlightDuration : 0.38f);
        float blockFrac = blockDur / (blockDur + flightDur);

        // ------------------------------------------------------------------ 1. DIVE-LEAP (Ground-Locked Leg Extension Push-Off -> Speed-Angled Flight!)
        bool divePushing = subU <= pushOffFrac;
        float pushOffT = divePushing ? Smoother01(subU / MathF.Max(1e-3f, pushOffFrac)) : 1f;
        float diveFlightT = divePushing ? 0f : Smoother01((subU - pushOffFrac) / MathF.Max(1e-3f, 1f - pushOffFrac));
        float diveU = Smoother01(subU);

        // Takeoff push-off drives pelvis UP & FORWARD away from the ground-locked feet so knees/hips visibly straighten to full extension!
        float pushGatherDip = -0.09f * MathF.Sin(pushOffT * MathF.PI) * (1f - 0.35f * speedRatio);
        float takeoffApexY = hipY * (0.94f + 0.10f * (1f - speedRatio));
        float takeoffFwd = float.Lerp(0.04f, 0.24f, speedRatio) * pushOffT;
        float flightArc = 4f * diveFlightT * (1f - diveFlightT);
        float catchEntryY = Math.Clamp(hipY * float.Lerp(0.76f, 0.64f, speedRatio), 0.56f, 0.86f);
        float diveComY = divePushing
            ? float.Lerp(hipY * 0.84f, takeoffApexY, pushOffT) + pushGatherDip
            : float.Lerp(takeoffApexY, catchEntryY, diveFlightT) + diveHeight * flightArc;
        float diveFwdShift = divePushing
            ? takeoffFwd
            : float.Lerp(takeoffFwd, 0.08f + 0.10f * speedRatio, diveFlightT);
        Vector3 diveHip = rollDir * diveFwdShift + Vector3.UnitY * diveComY;
        float diveSpinRad = (divePitchDeg * diveU) * Deg;
        Quaternion diveQ = Quaternion.CreateFromAxisAngle(spinAxis, diveSpinRad);

        // Arms punch upward-forward with launch angle (higher up at slow speed, longer forward reach at high speed), then reach down to catch!
        float armPunchY = hipY + (0.28f * (1f - speedRatio) + 0.06f);
        float diveHandY = divePushing
            ? float.Lerp(hipY * 0.72f, armPunchY, pushOffT)
            : float.Lerp(armPunchY, 0.065f, Smoother01(Math.Clamp((diveFlightT - 0.08f) / 0.86f, 0f, 1f)));
        float diveHandReach = divePushing
            ? float.Lerp(0.16f, catchReachZ * 0.75f, pushOffT)
            : float.Lerp(catchReachZ * 0.75f, catchReachZ, diveFlightT);
        Vector3 diveHandL = rollDir * diveHandReach + sideAxis * (shWidth + 0.03f) + Vector3.UnitY * diveHandY;
        Vector3 diveHandR = rollDir * diveHandReach - sideAxis * (shWidth + 0.03f) + Vector3.UnitY * diveHandY;

        // Legs: during push-off, feet stay planted on the floor BEHIND the accelerating hips (extending straight to transfer force!);
        // after toe-off, legs sweep smoothly into trailing airborne flight (higher lift at slow UP hop, flatter trail at fast sprint dive!).
        float pushFootBack = float.Lerp(0.06f, 0.24f + 0.20f * speedRatio, pushOffT);
        float diveFootLift = divePushing
            ? footY
            : footY + (0.22f + diveHeight * 0.82f) * MathF.Sin(diveFlightT * MathF.PI * 0.88f);
        float flightFootBack = float.Lerp(pushFootBack, 0.44f + 0.34f * speedRatio, diveFlightT);
        Vector3 diveFootL = -rollDir * (divePushing ? pushFootBack : flightFootBack) + sideAxis * hipX + Vector3.UnitY * diveFootLift;
        Vector3 diveFootR = -rollDir * (divePushing ? MathF.Max(0.02f, pushFootBack - 0.08f) : flightFootBack * 0.86f) - sideAxis * hipX + Vector3.UnitY * (divePushing ? footY : diveFootLift * 0.92f);
        Vector3 diveHead = diveHip + Vector3.Transform(Vector3.UnitY * (torsoLen + 0.18f), diveQ);
        diveHead.Y = MathF.Max(0.36f, diveHead.Y);

        // ------------------------------------------------------------------ 2. HAND-CATCH & ECCENTRIC CUSHIONING (Puddle & Maulder 2013)
        float catchU = Smoother01(subU);
        float catchComY = float.Lerp(catchEntryY, tuckComY, catchU);
        Vector3 catchHip = rollDir * float.Lerp(0.08f + 0.08f * speedRatio, 0.0f, catchU) + Vector3.UnitY * catchComY;
        // Hands stay locked on the floor from catchReachZ backward as body passes over them and elbows flex eccentrically!
        Vector3 catchHandL = rollDir * float.Lerp(catchReachZ, 0.12f, catchU) + sideAxis * (shWidth + 0.02f) + Vector3.UnitY * 0.055f;
        Vector3 catchHandR = rollDir * float.Lerp(catchReachZ, 0.12f, catchU) - sideAxis * (shWidth + 0.02f) + Vector3.UnitY * 0.055f;
        // Legs sweep forward-up and begin tucking into the roll!
        Vector3 catchFootL = catchHip + Vector3.Transform(Vector3.Lerp(new Vector3(hipX, -legLen * 0.80f, -0.18f), new Vector3(hipX, -0.24f, 0.18f), catchU), Quaternion.CreateFromAxisAngle(spinAxis, deg * Deg));
        Vector3 catchFootR = catchHip + Vector3.Transform(Vector3.Lerp(new Vector3(-hipX, -legLen * 0.76f, -0.10f), new Vector3(-hipX, -0.24f, 0.18f), catchU), Quaternion.CreateFromAxisAngle(spinAxis, deg * Deg));
        catchFootL.Y = MathF.Max(footY, catchFootL.Y);
        catchFootR.Y = MathF.Max(footY, catchFootR.Y);
        Vector3 catchHead = catchHip + Vector3.Transform(new Vector3(smoothHeadSide * 0.08f, torsoLen * 0.74f, 0.18f), Quaternion.CreateFromAxisAngle(spinAxis, deg * Deg));
        catchHead.Y = MathF.Max(0.26f, catchHead.Y);

        // ------------------------------------------------------------------ 3. GYMNAST HAND-PUSH BLOCK & SPEED-ANGLED LEAP EXIT (Takei / Yeadon / Knoll)
        bool pushBlocking = subU <= blockFrac;
        float blockT = pushBlocking ? Smoother01(subU / MathF.Max(1e-3f, blockFrac)) : 1f;
        float flightT = pushBlocking ? 0f : Smoother01((subU - blockFrac) / MathF.Max(1e-3f, 1f - blockFrac));
        float pushFlightArc = 4f * flightT * (1f - flightT); // Smooth airborne gymnast parabola!

        // Low speed pushes steep UP directly above the locked floor hands; high speed drives FORWARD-UP off the locked hands!
        float blockApexY = MathF.Min(1.12f, 0.055f + armLen * (0.94f - 0.10f * speedRatio) + torsoLen * (0.58f - 0.08f * speedRatio));
        float pushComY = pushBlocking
            ? float.Lerp(tuckComY, blockApexY, blockT)
            : float.Lerp(blockApexY, hipY * 0.88f, flightT) + pushJumpH * pushFlightArc;
        float blockFwdDrive = float.Lerp(0.02f, 0.24f, speedRatio) * blockT;
        float flightFwdCarry = float.Lerp(0.04f, 0.20f, speedRatio) * MathF.Sin(flightT * MathF.PI);
        Vector3 pushHip = rollDir * (pushBlocking ? blockFwdDrive : float.Lerp(blockFwdDrive, 0f, flightT) + flightFwdCarry) + Vector3.UnitY * pushComY;

        // Blocking subphase: hands stay LOCKED on the floor while shoulders drive up/forward to full arm extension;
        // Post-flight: arms sweep smoothly forward-up off liftoff!
        float pushHandBack = float.Lerp(0.04f, 0.22f, speedRatio);
        Vector3 pushHandL = pushBlocking
            ? rollDir * float.Lerp(0.08f, -pushHandBack, blockT) + sideAxis * (shWidth + 0.02f) + Vector3.UnitY * 0.055f
            : pushHip + rollDir * float.Lerp(0.06f, 0.36f + 0.10f * speedRatio, flightT) + sideAxis * (shWidth + 0.06f) + Vector3.UnitY * float.Lerp(-0.10f, 0.24f * pushFlightArc + 0.04f, flightT);
        Vector3 pushHandR = pushBlocking
            ? rollDir * float.Lerp(0.08f, -pushHandBack, blockT) - sideAxis * (shWidth + 0.02f) + Vector3.UnitY * 0.055f
            : pushHip + rollDir * float.Lerp(0.06f, 0.36f + 0.10f * speedRatio, flightT) - sideAxis * (shWidth + 0.06f) + Vector3.UnitY * float.Lerp(-0.10f, 0.24f * pushFlightArc + 0.04f, flightT);

        // Legs extend cleanly downward through the parabolic flight arc to land softly on both feet!
        Quaternion pushSpinQ = Quaternion.CreateFromAxisAngle(spinAxis, deg * Deg);
        Vector3 pushFootL = pushBlocking
            ? pushHip + Vector3.Transform(new Vector3(hipX, -0.45f - 0.25f * blockT, 0.14f), pushSpinQ)
            : Vector3.Lerp(pushHip + Vector3.Transform(new Vector3(hipX, -0.70f, 0.10f), pushSpinQ), new Vector3(hipX, footY, 0.14f), Smooth01((flightT - 0.35f) / 0.65f));
        Vector3 pushFootR = pushBlocking
            ? pushHip + Vector3.Transform(new Vector3(-hipX, -0.45f - 0.25f * blockT, 0.08f), pushSpinQ)
            : Vector3.Lerp(pushHip + Vector3.Transform(new Vector3(-hipX, -0.70f, 0.04f), pushSpinQ), new Vector3(-hipX, footY, -0.06f), Smooth01((flightT - 0.35f) / 0.65f));
        pushFootL.Y = MathF.Max(footY, pushFootL.Y);
        pushFootR.Y = MathF.Max(footY, pushFootR.Y);
        Vector3 pushHead = pushHip + Vector3.Transform(Vector3.UnitY * (torsoLen + 0.18f), pushSpinQ);
        pushHead.Y = MathF.Max(0.36f, pushHead.Y);

        // ------------------------------------------------------------------ 4. TUCKED SHOULDER/FEET ROLL (Smooth 360° C1 Blend!)
        Quaternion spinQ = Quaternion.CreateFromAxisAngle(spinAxis, deg * Deg);

        var leftArmPre = EvaluateRollArm(side: 1f, hx, wFwd, wSide, wBack, nDive, nCatch, nTuck, nPush, nStand, diveU, catchU, flightT, cfg.CatchElbowFlexDeg);
        var rightArmPre = EvaluateRollArm(side: -1f, hx, wFwd, wSide, wBack, nDive, nCatch, nTuck, nPush, nStand, diveU, catchU, flightT, cfg.CatchElbowFlexDeg);
        var leftLegPre = EvaluateRollLeg(side: 1f, wFwd, wSide, wBack, nDive, nCatch, nTuck, nPush, nStand, diveU, flightT);
        var rightLegPre = EvaluateRollLeg(side: -1f, wFwd, wSide, wBack, nDive, nCatch, nTuck, nPush, nStand, diveU, flightT);

        Vector3 tuckHip = new(0f, tuckComY, 0f);
        Vector3 tuckHead = tuckHip + Vector3.Transform(new Vector3(smoothHeadSide * 0.08f, torsoLen * 0.72f, 0.20f), spinQ);
        tuckHead.Y = MathF.Max(0.20f, tuckHead.Y);
        Vector3 tuckHandL = tuckHip + Vector3.Transform(new Vector3(shWidth, torsoLen * 0.65f, 0f) + leftArmPre.EndTarget, spinQ);
        Vector3 tuckHandR = tuckHip + Vector3.Transform(new Vector3(-shWidth, torsoLen * 0.65f, 0f) + rightArmPre.EndTarget, spinQ);
        Vector3 tuckFootL = tuckHip + Vector3.Transform(new Vector3(hipX, 0f, 0f) + leftLegPre.EndTarget, spinQ);
        Vector3 tuckFootR = tuckHip + Vector3.Transform(new Vector3(-hipX, 0f, 0f) + rightLegPre.EndTarget, spinQ);

        // ------------------------------------------------------------------ 5. Stand-Up Momentum Exit
        float standComY = hipY * 0.90f;
        Vector3 standHip = new(0f, standComY, 0f);
        Vector3 standHead = new(0f, standComY + torsoLen + 0.22f, 0.06f);
        Vector3 standHandL = new(shWidth + 0.06f, standComY - 0.04f, 0.34f);
        Vector3 standHandR = new(-(shWidth + 0.06f), standComY - 0.04f, 0.34f);
        Vector3 standFootL = new(hipX, footY, 0.14f);
        Vector3 standFootR = new(-hipX, footY, -0.10f);

        // ------------------------------------------------------------------ Blend All Phase Outputs Smoothly
        float targetComY = Math.Clamp(
            diveComY * nDive + catchComY * nCatch + tuckComY * nTuck + pushComY * nPush + standComY * nStand,
            0.38f, 1.85f);

        Vector3 hipChar = diveHip * nDive + catchHip * nCatch + tuckHip * nTuck + pushHip * nPush + standHip * nStand;
        Vector3 headChar = diveHead * nDive + catchHead * nCatch + tuckHead * nTuck + pushHead * nPush + standHead * nStand;
        Vector3 handLChar = diveHandL * nDive + catchHandL * nCatch + tuckHandL * nTuck + pushHandL * nPush + standHandL * nStand;
        Vector3 handRChar = diveHandR * nDive + catchHandR * nCatch + tuckHandR * nTuck + pushHandR * nPush + standHandR * nStand;
        Vector3 footLChar = diveFootL * nDive + catchFootL * nCatch + tuckFootL * nTuck + pushFootL * nPush + standFootL * nStand;
        Vector3 footRChar = diveFootR * nDive + catchFootR * nCatch + tuckFootR * nTuck + pushFootR * nPush + standFootR * nStand;

        // Spine & head-safe neck shaping (chin-to-chest & off-axis turn start during late DiveLeap & HandCatch!)
        float catchTuckFactor = Smooth01((diveU - 0.55f) / 0.45f) * nDive + nCatch + nTuck;
        float pushArchFactor = (1f - flightT) * nPush;
        float spinePitch = (-14f * nDive * (1f - diveU * 0.5f) + 22f * nCatch + 36f * nTuck + (-10f * pushArchFactor + 8f * flightT * nPush) + 10f * nStand) * Deg;
        float chestPitch = (-10f * nDive * (1f - diveU * 0.5f) + 20f * nCatch + 34f * nTuck + (-8f * pushArchFactor + 6f * flightT * nPush) + 8f * nStand) * Deg;
        float spineRoll = -smoothHeadSide * (8f * (nCatch + nTuck) * wFwd) * Deg;

        float neckPitch = (-18f * nDive * (1f - diveU) + headTuckDeg * catchTuckFactor - 12f * nPush * flightT) * Deg;
        float neckYaw = smoothHeadSide * (headYawDeg * (0.75f * nCatch + nTuck)) * Deg;
        float neckRoll = -smoothHeadSide * (24f * (0.75f * nCatch + nTuck)) * Deg;

        // Parkour diagonal shoulder lead (Puddle & Maulder 2013: scapula -> opposite hip prevents spinal impact!)
        float diagWeight = (0.75f * nCatch + nTuck) * wFwd;
        float diagYaw = smoothHeadSide * diagYawCfg * Deg * diagWeight;
        float diagRoll = -smoothHeadSide * (diagYawCfg * 0.78f) * Deg * diagWeight;

        // Strictly anatomical poles
        Vector3 elbowBack = Vector3.Transform(-Vector3.UnitZ, spinQ);
        Vector3 kneeFwd = Vector3.Transform(Vector3.UnitZ, spinQ);
        Vector3 leftElbowPole = (handLChar + headChar) * 0.5f + elbowBack * 0.55f + Vector3.UnitX * 0.28f;
        Vector3 rightElbowPole = (handRChar + headChar) * 0.5f + elbowBack * 0.55f - Vector3.UnitX * 0.28f;
        Vector3 leftKneePole = (hipChar + footLChar) * 0.5f + kneeFwd * 0.55f + Vector3.UnitX * 0.08f;
        Vector3 rightKneePole = (hipChar + footRChar) * 0.5f + kneeFwd * 0.55f - Vector3.UnitX * 0.08f;

        bool footPushOffLock = nDive > 0.45f && divePushing;
        bool handGroundLock = (nCatch > 0.35f) || (nPush > 0.35f && pushBlocking);
        bool handsPlanted = handGroundLock || (nDive > 0.50f && diveFlightT > 0.88f);
        bool feetPlanted = footPushOffLock || (nStand > 0.50f && deg > 295f) || (nPush > 0.50f && flightT > 0.86f);
        bool airborne = (nDive > 0.50f && !divePushing && diveFlightT < 0.88f) || (nPush > 0.50f && !pushBlocking && flightT < 0.88f);
        float activeElevDeg = nPush > 0.45f ? pushLaunchElevDeg : diveLaunchElevDeg;

        float headWorldPitchDeg = deg + headTuckDeg * catchTuckFactor;

        return new ParametricRollSample
        {
            BlendWeight = 1f,
            HorizontalFactor = wSide,
            SpinAxis = spinAxis,
            SpinAngleRad = deg * Deg,
            TargetComHeight = targetComY,
            DiagonalLeadYawRad = diagYaw,
            DiagonalLeadRollRad = diagRoll,

            DiveWeight = diveW,
            CatchWeight = catchW,
            TuckWeight = tuckW,
            PushLeapWeight = pushW,
            StandWeight = standW,
            EffectorDrivenBlend = Math.Clamp(nDive + nCatch + nPush, 0f, 1f),

            HipPosChar = hipChar,
            HipRotChar = spinQ,
            HeadTargetChar = headChar,
            HeadWorldPitchRad = headWorldPitchDeg * Deg,
            LeftHandTargetChar = handLChar,
            RightHandTargetChar = handRChar,
            LeftElbowPoleChar = leftElbowPole,
            RightElbowPoleChar = rightElbowPole,
            LeftFootTargetChar = footLChar,
            RightFootTargetChar = footRChar,
            LeftKneePoleChar = leftKneePole,
            RightKneePoleChar = rightKneePole,
            HandsPlanted = handsPlanted,
            FeetPlanted = feetPlanted,
            Airborne = airborne,
            FootPushOffLock = footPushOffLock,
            HandGroundLock = handGroundLock,
            SpeedRatio = speedRatio,
            LaunchElevationRad = activeElevDeg * Deg,

            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            SpineRollRad = spineRoll,
            NeckPitchRad = neckPitch,
            NeckYawRad = neckYaw,
            NeckRollRad = neckRoll,

            LeftArm = leftArmPre,
            RightArm = rightArmPre,
            LeftLeg = leftLegPre,
            RightLeg = rightLegPre,
        };
    }

    private static RollLimbPose EvaluateRollArm(
        float side, float hx, float wFwd, float wSide, float wBack,
        float diveW, float catchW, float tuckW, float pushW, float standW,
        float diveU, float catchU, float flightT, float catchElbowDeg)
    {
        // DiveLeap: arms extend forward-up in pelvis frame to reach down toward floor ahead!
        Vector3 diveHand = new(side * 0.14f, float.Lerp(0.10f, 0.44f, diveU), float.Lerp(0.36f, 0.32f, diveU));
        // HandCatch: eccentric elbow flexion pulls hands from extended catch closer to shoulders/chest!
        float flexAmt = Math.Clamp(catchElbowDeg / 120f, 0.3f, 1f) * catchU;
        Vector3 catchHand = new(side * (0.14f - 0.08f * flexAmt), float.Lerp(0.42f, 0.04f, flexAmt), float.Lerp(0.34f, 0.24f, flexAmt));

        // Smooth C1 partition-of-unity 360° tucked roll (parkour diagonal / horizontal shoulder-wrap / backward roll)
        Vector3 donkeyHand = new(side * 0.04f, -0.14f, 0.30f);
        Vector3 wrapHand = new(-side * 0.16f, 0.04f, 0.22f);
        Vector3 backHand = new(side * 0.14f, 0.24f, 0.16f);
        Vector3 tuckHand = donkeyHand * wFwd + wrapHand * wSide + backHand * wBack;

        // Gymnast HandPushLeap: strong extension block then graceful upward-forward flight sweep!
        Vector3 pushHand = Vector3.Lerp(new Vector3(side * 0.12f, 0.48f, 0.16f), new Vector3(side * 0.16f, 0.22f, 0.44f), flightT);
        Vector3 standHand = new(side * 0.10f, -0.12f, 0.38f);

        float total = MathF.Max(1e-4f, diveW + catchW + tuckW + pushW + standW);
        Vector3 hand = (diveHand * diveW + catchHand * catchW + tuckHand * tuckW + pushHand * pushW + standHand * standW) / total;

        Vector3 openPole = new(side * 0.48f, -0.35f, -0.80f);
        Vector3 tuckPole = new Vector3(side * 0.55f, -0.50f, -0.66f) * wFwd
            + new Vector3(side * 0.72f, -0.45f, -0.52f) * wSide
            + new Vector3(side * 0.52f, -0.25f, 0.55f) * wBack;
        Vector3 pole = Vector3.Normalize((openPole * (diveW + catchW + pushW + standW) + tuckPole * tuckW) / total);

        return new RollLimbPose(hand * 0.5f + pole * 0.12f, hand, pole);
    }

    private static RollLimbPose EvaluateRollLeg(
        float side, float wFwd, float wSide, float wBack,
        float diveW, float catchW, float tuckW, float pushW, float standW,
        float diveU, float flightT)
    {
        // DiveLeap: athletic trailing extension with slight lead/trail scissor!
        Vector3 diveFoot = new(side * 0.04f, -0.76f, -0.16f + side * 0.06f * diveU);
        // HandCatch: knees start flexing smoothly into the roll tuck!
        Vector3 catchFoot = new(side * 0.05f, -0.48f, 0.04f);

        // Smooth C1 partition-of-unity 360° tucked legs
        Vector3 fwdTuckFoot = new(side * 0.06f, -0.22f, 0.16f);
        Vector3 sideTuckFoot = new(side * 0.08f, -0.25f, 0.22f);
        Vector3 backTuckFoot = new(side * 0.07f, -0.16f, 0.26f);
        Vector3 tuckFoot = fwdTuckFoot * wFwd + sideTuckFoot * wSide + backTuckFoot * wBack;

        // Gymnast HandPushLeap: compact push then clean extension down to land on both feet!
        Vector3 pushFoot = Vector3.Lerp(new Vector3(side * 0.06f, -0.56f, 0.12f), new Vector3(side * 0.04f, -0.78f, 0.08f + side * 0.06f), flightT);
        Vector3 standFoot = new(side * 0.04f, -0.68f, 0.08f + side * 0.10f);

        float total = MathF.Max(1e-4f, diveW + catchW + tuckW + pushW + standW);
        Vector3 foot = (diveFoot * diveW + catchFoot * catchW + tuckFoot * tuckW + pushFoot * pushW + standFoot * standW) / total;

        Vector3 tuckKneeRef = new Vector3(side * 0.09f, 0.14f, 0.34f) * wFwd
            + new Vector3(side * 0.06f, 0.12f, 0.32f) * wSide
            + new Vector3(side * 0.08f, 0.20f, 0.30f) * wBack;
        Vector3 kneeRef = (new Vector3(side * 0.04f, -0.36f, -0.04f) * diveW
            + new Vector3(side * 0.05f, -0.14f, 0.18f) * catchW
            + tuckKneeRef * tuckW
            + new Vector3(side * 0.05f, -0.26f, 0.18f) * pushW
            + new Vector3(side * 0.04f, -0.26f, 0.26f) * standW) / total;

        Vector3 kneePole = Vector3.Normalize(new Vector3(side * 0.12f, 0.15f + 0.50f * (tuckW / total), 0.92f));
        return new RollLimbPose(kneeRef, foot, kneePole);
    }
}

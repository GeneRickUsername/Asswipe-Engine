using System.Numerics;
using Asswipe.Shared.Components.Animation;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the purely parametric bipedal ground locomotion model (Standing, Walk, Jog, Run, Crouch, Crouch-Move).</summary>
public struct ParametricGaitInput
{
    /// <summary>Optional live-tunable motion config (falls back to <see cref="ProceduralMotionConfigComponent.Default"/>).</summary>
    public ProceduralMotionConfigComponent? Config;
    /// <summary>Smoothed ground speed (m/s).</summary>
    public float Speed;
    /// <summary>Reference walk speed (m/s, default ~2.2).</summary>
    public float WalkSpeed;
    /// <summary>Reference full run speed (m/s, default ~7.8).</summary>
    public float RunSpeed;
    /// <summary>Surveyor-wheel gait cycle phase in [0, 1). 0 = left heel-strike, 0.5 = right heel-strike.</summary>
    public float Phase;
    /// <summary>0 at stop .. 1 full stride (smoothly fades cyclic motion to idle).</summary>
    public float StrideAmount;
    /// <summary>0 standing .. 1 full crouch (may slightly overshoot up to ~1.25 on landings).</summary>
    public float Crouch;
    /// <summary>True when backpedaling (phase runs backwards).</summary>
    public bool Reverse;
    /// <summary>0 forward/back .. 1 pure sideways shuffle (attenuates sagittal pelvic/arm twist).</summary>
    public float SideStep;
    /// <summary>Overall locomotion blend weight 0..1.</summary>
    public float GaitWeight;
    /// <summary>Elapsed time (s) for quiet-standing postural sway and respiratory ribcage motion (Winter 1995).</summary>
    public float Time;
    /// <summary>Which leg leads the idle stance (+1 = Left leads, -1 = Right leads; 0 defaults to +1).</summary>
    public float IdleLeadSign;
}

/// <summary>Character-space procedural arm configuration (independent of mesh bind-pose T-pose/A-pose angles).</summary>
public readonly record struct ParametricArmSample(
    Vector3 UpperDir,
    Vector3 ForearmDir,
    Vector3 ElbowPoleDir,
    float ClavicleYaw,
    float ClaviclePitch,
    float SwingNorm,
    float ElbowFlexRad);

/// <summary>Full-body parametric ground locomotion output for one frame (character space: +X left, +Y up, +Z forward).</summary>
public struct ParametricGaitSample
{
    public float WalkWeight;
    public float JogWeight;
    public float RunWeight;
    public float CrouchWeight;
    /// <summary>Slow stealth Walk-Crouch moving weight (0..1, cycle_crouch_start / Alt+Ctrl).</summary>
    public float CrouchWalkWeight;
    /// <summary>Fast panther Jog-Crouch / Crouch-Run moving weight (0..1, cycle_crouch_run / Ctrl+Shift).</summary>
    public float CrouchJogWeight;
    public float StrideScale;
    public float StrideHeightScale;
    public float StanceWidthAdd;
    public float KneeSplayOut;

    // Pelvis / CoM
    public float PelvisDropY;
    public float PelvisBounceY;
    public float PelvisLateralX;
    public float PelvisForwardZ;
    public float PelvisPitch;
    public float PelvisYaw;
    public float PelvisRoll;

    // Spine, chest, neck (radians, character space) + stabilized Head effector target for FABRIK
    public float SpinePitch;
    public float SpineYaw;
    public float SpineRoll;
    public float ChestPitch;
    public float ChestYaw;
    public float NeckPitch;
    /// <summary>Atlanto-occipital head nod counter-extension (rad, split with NeckPitch so eyes stay level on horizon!).</summary>
    public float HeadPitch;
    /// <summary>Character-space head effector offset relative to rest head (stabilized forward &amp; centered, zero waddle!).</summary>
    public Vector3 HeadTargetOffset;

    // Contralateral arms
    public ParametricArmSample LeftArm;
    public ParametricArmSample RightArm;

    // Ankle pitch (radians: negative = dorsiflexion toes up, positive = plantarflexion toes down)
    public float LeftAnklePitch;
    public float RightAnklePitch;
}

/// <summary>
/// Purely procedural, zero-keyframe bipedal locomotion curves covering Standing, Walk, Jog, Run, Crouch, and Crouch-Move.
/// Grounded in Winter (1995), Blickhan (1989), and Novacheck (1998):
/// <list type="bullet">
/// <item><b>Straight sagittal leg line</b>: hip joint, knee joint, and foot align vertically along the hip centerline while standing/walking/running.</item>
/// <item><b>Controlled jog/run arms</b>: compact shoulder swing biased slightly back with ~80-95° elbow bend keeping forearms at chest/hip height (never reaching skyward).</item>
/// <item><b>Deep biomechanical crouch</b>: pelvis lowered both downwards and rearwards, stance knee/calf forcing the stance-side hip upward while the opposite hip rotates forward, back curled smoothly across spine+chest, and arms raised clear of the legs.</item>
/// </list>
/// </summary>
public static class ParametricGaitModel
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>Wraps a cycle phase into [0, 1).</summary>
    public static float Wrap01(float phase)
    {
        if (!float.IsFinite(phase)) return 0f;
        float w = phase % 1f;
        return w < 0f ? w + 1f : w;
    }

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

    /// <summary>Continuous stride length scale across Crouch-Move, Walk, Jog, and Run.</summary>
    public static float ComputeStrideScale(float speed, float walkSpeed, float runSpeed, float crouch)
    {
        float ws = MathF.Max(0.8f, walkSpeed);
        float rs = MathF.Max(ws + 1.0f, runSpeed);
        float s = MathF.Max(0f, speed);
        float c = Math.Clamp(crouch, 0f, 1f);

        float jogSpeed = ws + (rs - ws) * 0.48f;
        float walkToJog = Smooth01((s - ws * 0.85f) / MathF.Max(0.5f, jogSpeed - ws * 0.85f));
        float jogToRun = Smooth01((s - jogSpeed * 0.90f) / MathF.Max(0.5f, rs - jogSpeed * 0.90f));

        // Multi-frame MGSV GIF-traced stride scales across all 5 distinct bipedal gaits (for strideLength = 0.40 m):
        // - Walk (sheet_walk_full.png): deliberate tactical stalk (~0.74 m step span -> 1.85x)
        // - Jog (sheet_idle_jog.png): agile rhythmic stealth-jog (~0.92 m span -> 2.30x)
        // - Run/Sprint (sheet_12.png): explosive triple-extension high-knee flight (~1.06 m span -> 2.65x)
        // - Walk Crouch (cycle_crouch_start): short careful creeping step (1.06x)
        // - Jog Crouch (cycle_crouch_run): wide driving panther crouch-run stride (1.56x)
        float uprightScale = 1.85f + 0.45f * walkToJog + 0.35f * jogToRun;
        float crouchJogRamp = Smooth01((s - ws * 0.85f) / MathF.Max(0.5f, 3.55f - ws * 0.85f));
        float crouchScale = float.Lerp(1.06f, 1.56f, crouchJogRamp);
        return uprightScale + (crouchScale - uprightScale) * c;
    }

    /// <summary>
    /// Computes the exact stance duty factor for a given speed, walk/run reference speeds, and crouch weight,
    /// so ground-synced surveyor phase (<c>cycleLength = stride / duty</c>) locks the stance foot to the ground
    /// with zero slip across Walk, Jog, Sprint (double-float flight), Walk Crouch, and Jog Crouch!
    /// </summary>
    public static float ComputeStanceDutyForSpeed(float speed, float walkSpeed, float runSpeed, float crouch)
    {
        float s = MathF.Max(0f, speed);
        float ws = MathF.Max(0.8f, walkSpeed > 0.1f ? walkSpeed : 2.2f);
        float rs = MathF.Max(ws + 1.0f, runSpeed > ws ? runSpeed : 7.8f);
        float c = Math.Clamp(crouch, 0f, 1f);
        float jogSpeed = ws + (rs - ws) * 0.48f;
        float jogRamp = Smooth01((s - ws * 0.88f) / MathF.Max(0.5f, jogSpeed - ws * 0.88f)) * (1f - c);
        float runRamp = Smooth01((s - jogSpeed * 0.90f) / MathF.Max(0.5f, rs - jogSpeed * 0.90f)) * (1f - c);
        float runIntensity = Math.Clamp(jogRamp * (1f - runRamp) * 0.48f + runRamp, 0f, 1f);
        float crouchJog = Smooth01((s - ws * 0.85f) / MathF.Max(0.5f, 3.55f - ws * 0.85f)) * c;
        return ComputeStanceDuty(runIntensity, c, crouchJog);
    }

    /// <summary>Evaluates all body, torso, arm, and ankle parametric curves for the current frame.</summary>
    public static ParametricGaitSample Evaluate(in ParametricGaitInput input)
    {
        float speed = float.IsFinite(input.Speed) ? MathF.Max(0f, input.Speed) : 0f;
        float ws = MathF.Max(0.8f, input.WalkSpeed > 0.1f ? input.WalkSpeed : 2.2f);
        float rs = MathF.Max(ws + 1.0f, input.RunSpeed > ws ? input.RunSpeed : 7.8f);
        float jogSpeed = ws + (rs - ws) * 0.48f;

        float phase = Wrap01(input.Phase);
        float theta = phase * MathF.Tau;
        float weight = Math.Clamp(float.IsFinite(input.GaitWeight) ? input.GaitWeight : 1f, 0f, 1f);
        float stride = Math.Clamp(float.IsFinite(input.StrideAmount) ? input.StrideAmount : 0f, 0f, 1f) * weight;
        float crouchRaw = Math.Clamp(float.IsFinite(input.Crouch) ? input.Crouch : 0f, 0f, 1.3f);
        float crouch = Math.Clamp(crouchRaw, 0f, 1f);
        float sideStep = Math.Clamp(float.IsFinite(input.SideStep) ? input.SideStep : 0f, 0f, 1f);
        float sagittal = 1f - 0.75f * sideStep;
        float leadSign = input.IdleLeadSign < 0f ? -1f : 1f;

        // Continuous 5-regime bipedal locomotion weights:
        // 1. Walk (upright ~1.1-2.2 m/s)  2. Jog (upright ~3.8 m/s)  3. Run/Sprint (upright ~5.5 m/s)
        // 4. Walk Crouch (slow stealth creep <= 1.85 m/s)  5. Jog Crouch (fast MGSV panther crouch-run ~3.5-3.85 m/s)!
        float moving = Smooth01(speed / MathF.Max(0.25f, ws * 0.48f)) * stride;
        float jogRamp = Smooth01((speed - ws * 0.88f) / MathF.Max(0.5f, jogSpeed - ws * 0.88f)) * (1f - crouch);
        float runRamp = Smooth01((speed - jogSpeed * 0.90f) / MathF.Max(0.5f, rs - jogSpeed * 0.90f)) * (1f - crouch);
        float crouchJogRamp = Smooth01((speed - ws * 0.85f) / MathF.Max(0.5f, 3.55f - ws * 0.85f)) * crouch;

        float walkW = moving * (1f - jogRamp) * (1f - crouch);
        float jogW = moving * jogRamp * (1f - runRamp);
        float runW = moving * runRamp;
        float crouchWalkW = moving * crouch * (1f - crouchJogRamp);
        float crouchJogW = moving * crouch * crouchJogRamp;

        float cosT = MathF.Cos(theta);
        float sinT = MathF.Sin(theta);

        // Quiet standing breathing (Winter 1995): microscopic posture life without ever drifting pelvis off the travel line.
        float idleWeight = (1f - stride) * weight;
        float t = float.IsFinite(input.Time) ? input.Time : 0f;
        float breath = MathF.Sin(t * 1.55f) * idleWeight;
        float swayML = MathF.Sin(t * 0.75f) * idleWeight;
        float swayAP = MathF.Cos(t * 0.55f) * idleWeight;

        // ------------------------------------------------------------------ Pelvis & CoM
        var cfg = input.Config ?? ProceduralMotionConfigComponent.Default;
        float crouchDropCfg = cfg.CrouchDropY > 0.05f ? cfg.CrouchDropY : 0.43f;
        float crouchBackCfg = cfg.CrouchBackZ >= 0f ? cfg.CrouchBackZ : 0.15f;
        float walkBounceCfg = cfg.WalkBounceAmp >= 0f ? cfg.WalkBounceAmp : 0.022f;
        float runBounceCfg = cfg.RunBounceAmp >= 0f ? cfg.RunBounceAmp : 0.034f;
        float crouchSpineCfg = cfg.CrouchSpinePitchDeg > 1f ? cfg.CrouchSpinePitchDeg : 34.0f;
        float crouchChestCfg = cfg.CrouchChestPitchDeg > 1f ? cfg.CrouchChestPitchDeg : 24.0f;
        float crouchHeadFwdCfg = cfg.CrouchHeadForwardZ >= 0f ? cfg.CrouchHeadForwardZ : 0.28f;
        float crouchHipRiseCfg = cfg.CrouchHipRiseDeg >= 0f ? cfg.CrouchHipRiseDeg : 11.5f;
        float crouchHipYawCfg = cfg.CrouchHipYawDeg >= 0f ? cfg.CrouchHipYawDeg : 11.5f;

        // Multi-frame MGSV GIF-traced CoM heights across ALL 5 bipedal gaits:
        // - Idle: tactical bent-knee ready stance (-0.078 m)
        // - Walk (sheet_walk_full.png): grounded athletic stalk with unlocked knees (-0.088 m)
        // - Jog (sheet_idle_jog.png): springy mid-drop (-0.072 m)
        // - Run/Sprint (sheet_12.png): low driving sprinter power wedge (-0.055 m)
        // - Idle Crouch: deep half-kneel (-0.49 m)
        // - Walk Crouch (cycle_crouch_start): ULTRA-LOW stealth creep (-0.43 m — stays hidden behind low cover!)
        // - Jog Crouch (cycle_crouch_run F24-F62): raised hips (-0.33 m) + flat horizontal back for fast panther strides!
        float uprightBaseDrop = -0.078f * idleWeight - 0.088f * walkW - 0.072f * jogW - 0.055f * runW;
        float crouchIdleDeep = MathF.Max(crouchDropCfg, 0.49f);
        float crouchMoveLift = 0.06f * crouchWalkW + 0.16f * crouchJogW;
        float crouchDrop = -(crouchIdleDeep - crouchMoveLift) * crouchRaw + uprightBaseDrop * (1f - crouch);

        // Distinct bounce dynamics per gait:
        // - Walk: gentle inverted pendulum; Jog: rhythmic springy SLIP; Sprint: explosive aerial-flight SLIP;
        // - Walk Crouch: near-zero vertical bob (0.008 m quiet glide); Jog Crouch: rhythmic panther drive (0.024 m)!
        float walkBounceAmp = walkBounceCfg * 0.90f * walkW;
        float walkBounce = -walkBounceAmp * 0.5f * (1f + MathF.Cos(2f * theta));

        float slipAmp = (runBounceCfg * 1.15f * jogW + runBounceCfg * 1.85f * runW);
        float flightWave = -MathF.Cos(2f * (theta - 0.18f * MathF.Tau)); // -1 at mid-stance, +1 at mid-flight!
        float slipBounce = slipAmp * (-0.18f + 1.05f * flightWave);

        float crouchBounceAmp = 0.008f * crouchWalkW + 0.024f * crouchJogW;
        float crouchBounce = crouchBounceAmp * (0.5f - 0.5f * MathF.Cos(2f * theta));

        float bounceY = walkBounce + slipBounce + crouchBounce + 0.004f * breath;

        // Lateral CoM weight transfer over the stance foot (+X left during left stance [0, 0.5), -X right during [0.5, 1)):
        float lateralAmp = (0.020f * walkW + 0.013f * jogW + 0.010f * runW + 0.022f * crouchWalkW + 0.030f * crouchJogW) * sagittal;
        float pelvisLatX = lateralAmp * sinT + 0.0015f * swayML;

        // Pelvic yaw: Walk natural tactical counter-twist (5.5°), Jog rhythmic (8.5°), Sprint powerful (12.5°), Walk Crouch (9°), Jog Crouch (14°)!
        float uprightYawAmp = (5.5f * walkW + 8.5f * jogW + 12.5f * runW) * Deg * sagittal;
        float crouchYawGain = (9.0f * crouchWalkW + MathF.Max(14.0f, crouchHipYawCfg) * crouchJogW);
        float crouchTransferYaw = (crouchYawGain * sinT - 4.0f * (crouchWalkW + crouchJogW) * cosT) * Deg * sagittal;
        // Mirror idle hip blade cleanly with whichever leg is leading (+1 Left lead -> blade right -6.5°, -1 Right lead -> blade left +6.5°)!
        float idleBlade = leadSign * (-6.5f * (1f - crouch) - 8.0f * crouch) * Deg * (1f - stride);
        float pelvisYaw = -uprightYawAmp * cosT + crouchTransferYaw + idleBlade + 0.25f * Deg * swayML;

        // Pelvic roll (+Z lifts Left hip +X, -Z lifts Right hip -X):
        float uprightRollAmp = (2.8f * walkW + 3.6f * jogW + 4.5f * runW) * Deg * sagittal;
        float crouchHipRiseRoll = (10.0f * crouchWalkW + MathF.Max(13.0f, crouchHipRiseCfg) * crouchJogW) * Deg * sagittal;
        float pelvisRoll = (uprightRollAmp + crouchHipRiseRoll) * sinT + 0.15f * Deg * swayML;

        // Multi-frame MGSV GIF-traced torso leans (hips->chest ≈ PelvisPitch + SpinePitch + ChestPitch - ~10° bind lordosis):
        // - Idle: ~12° ready poise; Walk (sheet_walk_full.png): ~16° tactical athletic slouch
        // - Jog (sheet_idle_jog.png): ~27° unified agile forward lean; Sprint (sheet_12.png): ~43° explosive forward power wedge!
        // - Idle Crouch: ~52° chest over front thigh
        // - Walk Crouch: ~50° compact low stealth creep; Jog Crouch: ~64° flat horizontal panther back!
        float crouchPelvisDeg = 38.0f * (1f - stride) + 35.0f * crouchWalkW + 40.0f * crouchJogW;
        float pelvisPitch = (8.5f * idleWeight * (1f - crouch) + 9.5f * walkW + 18.5f * jogW + 28.5f * runW + crouchPelvisDeg * crouch) * Deg + 0.2f * Deg * swayAP;
        float pelvisFwdZ = (0.025f * walkW + 0.075f * jogW + 0.125f * runW) - (0.080f * (1f - stride) + 0.075f * crouchWalkW + 0.055f * crouchJogW) * crouch + 0.0015f * swayAP;

        // ------------------------------------------------------------------ Spine, Chest & Neck
        float speedTorsoPitch = (8.5f * idleWeight * (1f - crouch) + 13.5f * walkW + 18.5f * jogW + 25.0f * runW) * Deg;
        if (input.Reverse) speedTorsoPitch *= 0.45f;

        float crouchSpineActual = 24.0f * (1f - stride) + 25.0f * crouchWalkW + MathF.Min(31.0f, crouchSpineCfg) * crouchJogW;
        float crouchChestActual = 16.0f * (1f - stride) + 17.0f * crouchWalkW + MathF.Min(21.0f, crouchChestCfg) * crouchJogW;
        float spinePitch = speedTorsoPitch * 0.52f + crouchSpineActual * Deg * crouch - 0.5f * Deg * breath;
        float chestPitch = speedTorsoPitch * 0.48f + crouchChestActual * Deg * crouch - 1.3f * Deg * breath;

        // Full thoracic counter-rotation & full counter-roll keep upper chest & head steady facing straight forward!
        float counterGain = 1.05f * walkW + 1.15f * jogW + 1.28f * runW + 1.0f * crouchWalkW + 1.15f * crouchJogW;
        float totalCounterYaw = -pelvisYaw * (moving > 1e-3f ? counterGain / MathF.Max(1e-3f, moving) : 1f);
        float spineYaw = totalCounterYaw * 0.50f;
        float chestYaw = totalCounterYaw * 0.50f;
        float spineRoll = -pelvisRoll * 1.0f;

        // Cervical + atlanto-occipital horizon stabilization (keeps natural ~6-11° predator forward chin-tuck during jog/sprint
        // matching MGSV sheet_12.png instead of rigidly cranking the neck backward!).
        float totalTorsoPitch = pelvisPitch + spinePitch + chestPitch;
        float counterHead = -totalTorsoPitch * (0.82f - 0.06f * crouch - 0.08f * runW) + 1.1f * Deg * breath;
        float neckPitch = Math.Clamp(counterHead * 0.52f, -33f * Deg, 30f * Deg);
        float headPitch = Math.Clamp(counterHead - neckPitch, -36f * Deg, 36f * Deg);

        // Stabilized Head effector target (X = 0 dead-center on travel line, forward Z counterbalance in crouch & sprint!).
        float headForwardZ = 0.045f * walkW + 0.11f * jogW + 0.19f * runW + crouchHeadFwdCfg * crouch;
        float headDropY = crouchDrop + bounceY * (1f - 0.55f * crouch) - 0.14f * crouch;
        Vector3 headOffset = new(0f, headDropY, headForwardZ);

        // ------------------------------------------------------------------ Contralateral Arm Swing
        // Phase-lock arm pump to the actual dynamic leg peak split!
        float runIntensityArm = Math.Clamp(jogW * 0.52f + runW, 0f, 1f);
        float dutyArm = ComputeStanceDuty(runIntensityArm, crouch, crouchJogW);
        float armPhase = Wrap01(phase + (0.50f - dutyArm) * 0.85f);
        float armCosT = MathF.Cos(armPhase * MathF.Tau);
        var leftArm = EvaluateArm(side: 1f, leadSign, armCosT, stride, walkW, jogW, runW, crouch, crouchWalkW, crouchJogW, sagittal, breath, in cfg);
        var rightArm = EvaluateArm(side: -1f, leadSign, armCosT, stride, walkW, jogW, runW, crouch, crouchWalkW, crouchJogW, sagittal, breath, in cfg);

        // ------------------------------------------------------------------ Straight-Line Leg & Foot Metrics
        float strideScale = ComputeStrideScale(speed, ws, rs, crouch);
        // Multi-frame MGSV GIF-traced vertical foot clearance across ALL 5 gaits (strideHeight = 0.11 m):
        // - Walk (sheet_walk_full.png): ~13 cm clean passing clearance (1.20x)
        // - Jog (sheet_idle_jog.png): ~34 cm crisp rear heel fold / horizontal trailing shin (3.08x!)
        // - Sprint (sheet_12.png): ~43 cm folded glute-kick + high-knee flight without straightening leg into arabesque (3.90x!)
        // - Walk Crouch: low ~8.5 cm silent floor-skimming step (0.78x)
        // - Jog Crouch: brisk ~18 cm panther rear boot kick (1.65x)!
        float crouchHeightScale = float.Lerp(0.78f, 1.65f, crouchJogRamp);
        float strideHeightScale = crouchHeightScale * crouch + (1.0f - crouch) * (1.20f + 1.88f * jogRamp + 0.82f * runRamp);
        float stanceWidthAdd = (0.020f + 0.012f * crouchJogRamp) * crouch;
        float kneeSplayOut = (0.05f + 0.03f * crouchJogRamp) * crouch;

        // Separate jogIntensity vs sprintIntensity so Jog gets its crisp horizontal-shin heel fold while Sprint hits full high-knee flight!
        float runIntensity = Math.Clamp(jogW * 0.50f + runW, 0f, 1f);
        float leftAnkle = EvaluateAnklePitch(phase, stride, runIntensity, crouch, sideSign: 1f, leadSign);
        float rightAnkle = EvaluateAnklePitch(Wrap01(phase + 0.5f), stride, runIntensity, crouch, sideSign: -1f, leadSign);

        return new ParametricGaitSample
        {
            WalkWeight = walkW,
            JogWeight = jogW,
            RunWeight = runW,
            CrouchWeight = crouch,
            CrouchWalkWeight = crouchWalkW,
            CrouchJogWeight = crouchJogW,
            StrideScale = strideScale,
            StrideHeightScale = strideHeightScale,
            StanceWidthAdd = stanceWidthAdd,
            KneeSplayOut = kneeSplayOut,

            PelvisDropY = crouchDrop,
            PelvisBounceY = bounceY,
            PelvisLateralX = pelvisLatX,
            PelvisForwardZ = pelvisFwdZ,
            PelvisPitch = pelvisPitch,
            PelvisYaw = pelvisYaw,
            PelvisRoll = pelvisRoll,

            SpinePitch = spinePitch,
            SpineYaw = spineYaw,
            SpineRoll = spineRoll,
            ChestPitch = chestPitch,
            ChestYaw = chestYaw,
            NeckPitch = neckPitch,
            HeadPitch = headPitch,
            HeadTargetOffset = headOffset,

            LeftArm = leftArm,
            RightArm = rightArm,

            LeftAnklePitch = leftAnkle,
            RightAnklePitch = rightAnkle,
        };
    }

    private static ParametricArmSample EvaluateArm(
        float side, float leadSign, float cosT, float stride, float walkW, float jogW, float runW, float crouch, float crouchWalkW, float crouchJogW,
        float sagittal, float breath, in ProceduralMotionConfigComponent cfg)
    {
        // Contralateral phase: Left arm (+1) swings forward at phase 0.5 (-cosT); Right arm (-1) swings forward at phase 0.0 (+cosT).
        float swingNorm = -side * cosT * sagittal;
        float forwardSwing01 = 0.5f + 0.5f * swingNorm;
        bool isLeadSide = (side * leadSign) > 0f;

        // Multi-frame MGSV GIF-traced arm motion across ALL 5 distinct bipedal gaits:
        // 1. Walk (sheet_walk_full.png): relaxed natural ±17.5° pendulum swing beside thighs/hips, soft 16-30° elbow bend!
        // 2. Jog (sheet_idle_jog.png): dynamic ±36° pump (+18° front to -54° rear!), 80-96° runner's bend (rear elbow drives clearly behind ribs!)
        // 3. Run/Sprint (sheet_12.png): explosive ±52° "cheek-to-hip" pump (+30° front fist at collarbone/upper chest, -74° rear elbow high behind back!)
        // 4. Walk Crouch: low protective creeping arms (-22° ± 10°, 44-56° soft bend) near knees/thighs!
        // 5. Jog Crouch: brisk panther arm pump (-30° ± 20°, 74-88° compact bend) beside ribs/thighs!
        float walkAmp = 17.5f;
        float jogAmp = 36.0f;
        float runAmp = (cfg.ArmSwingRunDeg > 1f ? MathF.Max(50f, MathF.Min(56f, cfg.ArmSwingRunDeg + 6f)) : 52f);
        float swingAmp = (walkAmp * walkW + jogAmp * jogW + runAmp * runW + 10.0f * crouchWalkW + 20.0f * crouchJogW) * Deg;
        // Subtle idle contralateral rest matched to whichever leg leads (lead-side arm hangs slightly behind, trail-side slightly forward)!
        // In Jog & Sprint, bias backward (-18° / -22°) so the rear elbow clears cleanly BEHIND the forward-leaning torso!
        float idleArmStagger = isLeadSide ? -4.5f : 2.5f;
        float uprightBias = (idleArmStagger * (1f - stride) - 3.0f * walkW - 18.0f * jogW - 22.0f * runW) * Deg;

        // Mirror crouch idle asymmetric arms with whichever leg leads (lead-side hangs beside front thigh, trail-side cocks ready!)
        float crouchIdleAngle = isLeadSide ? -16.0f : -70.0f;
        float crouchMoveW = crouchWalkW + crouchJogW;
        float crouchJogFrac = crouchMoveW > 1e-4f ? crouchJogW / crouchMoveW : 0f;
        float crouchMoveAngle = float.Lerp(-22.0f, -30.0f, crouchJogFrac);
        float crouchBias = float.Lerp(crouchIdleAngle, crouchMoveAngle, stride) * Deg;
        float swingBias = uprightBias * (1f - crouch) + crouchBias * crouch;
        float swingAngle = swingBias + swingAmp * swingNorm;

        // Subtle shoulder abduction clears hips when upright; stays tucked close to torso/thighs in crouch!
        float uprightAbd = (8.0f + 1.5f * walkW + 3.5f * jogW + 6.0f * runW) * Deg;
        float crouchAbd = (isLeadSide ? 8.0f : 12.0f) * (1f - stride) * Deg + float.Lerp(10.0f, 14.0f, crouchJogFrac) * stride * Deg;
        float abduction = uprightAbd * (1f - crouch) + crouchAbd * crouch + 0.9f * Deg * breath;

        float runElbBase = cfg.ArmElbowRunDeg > 10f ? MathF.Max(98f, cfg.ArmElbowRunDeg + 8f) : 104f;
        float idleElbow = 25f * Deg;
        float walkElbow = float.Lerp(16f, 30f, forwardSwing01) * Deg;
        float jogElbow = float.Lerp(80f, 98f, forwardSwing01) * Deg;
        float runElbow = float.Lerp(74f, runElbBase + 4f, forwardSwing01) * Deg;
        float crouchWalkElb = float.Lerp(44f, 56f, forwardSwing01);
        float crouchJogElb = float.Lerp(74f, 88f, forwardSwing01);
        float crouchMoveElb = float.Lerp(crouchWalkElb, crouchJogElb, crouchJogFrac);
        float crouchElbow = ((isLeadSide ? 38f : 92f) * (1f - stride) + crouchMoveElb * stride) * Deg;

        float activeMoveW = Math.Clamp(walkW + jogW + runW, 0f, 1f);
        float uprightElbow = activeMoveW > 1e-3f
            ? (walkElbow * walkW + jogElbow * jogW + runElbow * runW) / activeMoveW
            : idleElbow;
        uprightElbow = idleElbow + (uprightElbow - idleElbow) * activeMoveW;
        float elbowFlex = uprightElbow + (crouchElbow - uprightElbow) * crouch;

        // Cross-chest horizontal adduction scales distinctly per gait (relaxed neutral in Walk, strong across sternum in Jog/Sprint!).
        float inwardAngle = (0.04f + 0.06f * walkW + 0.42f * jogW + 0.56f * runW + 0.16f * crouchWalkW + 0.38f * crouchJogW) * (0.45f + 0.55f * forwardSwing01);

        // Upper arm direction in character space (hanging from shoulder: -Y down, +Z forward, side * +X outward).
        Vector3 upperDir = Vector3.Normalize(new Vector3(
            side * MathF.Sin(abduction),
            -MathF.Cos(swingAngle) * MathF.Cos(abduction),
            MathF.Sin(swingAngle) * MathF.Cos(abduction)));

        // Allow sprinter front forearm to pump up to 118° (upper-chest / collarbone peak, NEVER punching face or flattening horizontally!)
        float maxForearmPitch = float.Lerp(106f, 118f, Math.Clamp(jogW * 0.40f + runW, 0f, 1f)) * Deg;
        float forearmPitch = Math.Clamp(swingAngle + elbowFlex, -24f * Deg, maxForearmPitch);
        float cosIn = MathF.Cos(inwardAngle);
        float sinIn = MathF.Sin(inwardAngle);
        float forearmX = side * (MathF.Sin(abduction) * 0.35f - sinIn * MathF.Max(0.25f, MathF.Sin(MathF.Max(0f, forearmPitch))));
        Vector3 forearmDir = Vector3.Normalize(new Vector3(
            forearmX,
            -MathF.Cos(forearmPitch),
            MathF.Sin(forearmPitch) * cosIn));

        // Anatomical elbow pole: behind (-Z), slightly outward and down.
        Vector3 elbowPole = Vector3.Normalize(new Vector3(side * 0.42f, -0.35f, -0.84f));

        // Subtle clavicle protraction/retraction & respiratory elevation (gentle tactical shoulder forward round in walk/jog/sprint).
        float clavicleYaw = -side * swingNorm * (3.0f * walkW + 5.0f * jogW + 7.0f * runW + 2.0f * stride * crouch) * Deg;
        float claviclePitch = (2.5f * walkW + 3.0f * jogW + 4.0f * runW + 4.5f * crouch) * Deg + 1.6f * Deg * breath;

        return new ParametricArmSample(upperDir, forearmDir, elbowPole, clavicleYaw, claviclePitch, swingNorm, elbowFlex);
    }

    /// <summary>
    /// Ground-contact stance duty factor per stride cycle across all 5 bipedal gaits (Novacheck 1998 + MGSV GIF traces):
    /// Walk = 0.50, Jog = 0.42, Full Sprint = 0.32 (true double-float aerial flight!), Walk Crouch = 0.54 (extra stability),
    /// Jog Crouch = 0.44 (agile panther crouch-run)!
    /// </summary>
    public static float ComputeStanceDuty(float runIntensity, float crouch = 0f, float crouchJog = 0f)
    {
        float c = Math.Clamp(crouch, 0f, 1f);
        float cj = Math.Clamp(crouchJog, 0f, 1f);
        float run = Math.Clamp(runIntensity, 0f, 1f) * (1f - c);
        float uprightDuty = float.Lerp(0.50f, 0.32f, Smooth01(run));
        float crouchDuty = float.Lerp(0.54f, 0.44f, cj);
        return float.Lerp(uprightDuty, crouchDuty, c);
    }

    /// <summary>
    /// 0..1 high-knee drive envelope during the mid-to-late aerial swing of jogging/sprinting (Image 1),
    /// used to elevate the knee pole high forward so the front thigh drives nearly horizontal before paw-back strike!
    /// </summary>
    public static float EvaluateHighKneeLift(float phase, float stanceDuty, float runIntensity, float strideAmount, float crouch = 0f)
    {
        float run = Math.Clamp(runIntensity, 0f, 1f) * (1f - Math.Clamp(crouch, 0f, 1f)) * Math.Clamp(strideAmount, 0f, 1f);
        if (run <= 1e-3f) return 0f;
        phase = Wrap01(phase);
        if (phase < stanceDuty) return 0f;
        float t = (phase - stanceDuty) / MathF.Max(0.1f, 1f - stanceDuty); // 0..1 across swing
        // Peaks around t = 0.62..0.78 (front thigh pumped high forward in mid-flight, right before active paw-back strike!)
        float env = MathF.Sin(Math.Clamp((t - 0.22f) / 0.72f, 0f, 1f) * MathF.PI);
        return env * env * run;
    }

    /// <summary>
    /// Parametric foot trajectory offset in character/world frame.
    /// <list type="bullet">
    /// <item><b>Stance [0, duty)</b>: strictly linear ground sweep from front strike to explosive rear triple-extension toe-off.</item>
    /// <item><b>Aerial Swing [duty, 1.0)</b>: when <c>duty &lt; 0.50</c> (jog/sprint), creates a true double-float flight phase!
    /// Early swing whips the heel high behind the glute (butt-kick recovery); mid-to-late swing drives HIGH KNEES
    /// forward ahead of the pelvis before active paw-back onto the forefoot!</item>
    /// </list>
    /// </summary>
    public static Vector3 EvaluateFootOffset(
        Vector3 baseOffset,
        Vector3 forwardDir,
        Vector3 rightDir,
        Vector3 upDir,
        float sideSign,
        float phase,
        float strideLength,
        float strideHeight,
        float strideAmount,
        float stanceWidthAdd,
        float runIntensity,
        float crouch = 0f,
        float crouchJog = 0f,
        float idleLeadSign = 1f)
    {
        float c = Math.Clamp(crouch, 0f, 1f);
        float cj = Math.Clamp(crouchJog, 0f, 1f) * c;
        float run = Math.Clamp(runIntensity, 0f, 1f) * (1f - c);
        float lead = idleLeadSign < 0f ? -1f : 1f;
        bool isLeadLeg = (sideSign * lead) > 0f;
        // True sprint high-knee flight kicks in strongly above Jog (runIntensity > 0.50), keeping Jog compact & mid-height!
        float sprintOnly = Smooth01((run - 0.45f) / 0.55f);
        Vector3 widened = baseOffset + rightDir * (sideSign * stanceWidthAdd);
        // Staggered tactical idle stance -> Deep half-kneel crouch stance (mirrored cleanly to whichever leg leads!):
        float uprightIdleStagger = (isLeadLeg ? 0.125f : -0.125f) * (1f - c);
        float crouchIdleStagger = (isLeadLeg ? 0.24f : -0.36f) * c;
        float crouchIdleRearLift = (!isLeadLeg ? 0.075f : 0f) * c * (1f - Math.Clamp(strideAmount, 0f, 1f));
        float idleStagger = (uprightIdleStagger + crouchIdleStagger) * (1f - Math.Clamp(strideAmount, 0f, 1f));
        if (strideAmount <= 1e-4f) return widened + forwardDir * idleStagger + upDir * crouchIdleRearLift;

        // Walk Crouch stays compact & tucked slightly rearward so trailing knee skims low; Jog Crouch drives wider forward panther strides!
        float crouchStrideBias = float.Lerp(-0.08f, -0.05f, cj) * c;
        float len = (strideLength * (1f + (0.06f + 0.18f * cj) * c)) * strideAmount;
        float h = strideHeight * strideAmount;
        phase = Wrap01(phase);

        float duty = ComputeStanceDuty(runIntensity, c, cj);
        // Walk stays balanced; Jog & Sprint keep rear push-off within crisp IK fold range (avoiding straight ballerina extension!)
        float frontStrike = len * (0.50f - 0.06f * run - 0.06f * sprintOnly);
        float rearToeOff = -len * (0.50f + 0.06f * run + 0.06f * sprintOnly);
        // Track the forward-leaning pelvis slightly during upright jog/sprint so rear swing folds tightly under the glute!
        float runHipBias = (0.045f * run + 0.045f * sprintOnly) * strideAmount;

        float along;
        float lift = 0f;
        if (phase < duty)
        {
            float t = phase / MathF.Max(0.1f, duty); // 0 -> 1 across stance
            along = float.Lerp(frontStrike, rearToeOff, t);
        }
        else
        {
            float t = (phase - duty) / MathF.Max(0.1f, 1f - duty); // 0 -> 1 across aerial swing
            // During Jog & Sprint early swing, pull the heel INWARD toward the hip as it lifts so the knee folds crisply
            // (~100-120° butt-kick, NEVER straightening out horizontally like an arabesque!), then drive high-knee & paw-back!
            float reachMax = frontStrike + len * (0.02f * run + 0.03f * sprintOnly);
            float pawSplit = float.Lerp(1.0f, 0.82f, Math.Clamp(run * 0.65f + sprintOnly * 0.35f, 0f, 1f));
            if (t < pawSplit || run < 0.08f)
            {
                float u = run < 0.08f ? t : (t / pawSplit);
                // Early pull-in (u^0.86 in jog/sprint) snaps heel toward glute right as lift rises, producing a crisp folded shin!
                float uPullIn = MathF.Pow(Math.Clamp(u, 0f, 1f), 1f - 0.14f * run);
                along = float.Lerp(rearToeOff, run < 0.08f ? frontStrike : reachMax, Smooth01(uPullIn));
            }
            else
            {
                float u = (t - pawSplit) / MathF.Max(0.05f, 1f - pawSplit);
                along = float.Lerp(reachMax, frontStrike, Smooth01(u));
            }

            // Distinct swing lift curves traced from MGSV 12-frame reference sheets:
            // - Walk (sheet_walk_full.png): crisp passing-phase knee bend (~13 cm peak around t = 0.44)
            // - Jog (sheet_idle_jog.png): dramatic mid-early rear heel fold (peaks around t = 0.36 with folded horizontal shin!)
            // - Sprint (sheet_12.png): folded glute-kick peak (t = 0.34) flowing into sustained high-knee flight hold (t = 0.56..0.82)!
            float walkArc = MathF.Sin(MathF.Pow(t, 0.88f) * MathF.PI);
            float buttKickFold = MathF.Sin(Math.Clamp((t - 0.04f) / 0.64f, 0f, 1f) * MathF.PI);
            float highKneeHold = MathF.Sin(Math.Clamp((t - 0.24f) / 0.76f, 0f, 1f) * MathF.PI);
            float jogCurve = MathF.Max(buttKickFold * 1.02f, highKneeHold * 0.58f);
            float sprintCurve = MathF.Max(buttKickFold * 1.04f, highKneeHold * 0.82f);
            float uprightCurve = float.Lerp(walkArc, float.Lerp(jogCurve, sprintCurve, sprintOnly), run);
            float crouchCurve = float.Lerp(walkArc * 0.90f, MathF.Max(walkArc, buttKickFold * 0.95f), cj);
            float liftCurve = float.Lerp(uprightCurve, crouchCurve, c);
            lift = liftCurve * h;
        }

        return widened + forwardDir * (along + idleStagger + crouchStrideBias + runHipBias) + upDir * lift;
    }

    /// <summary>Ankle pitch across the stride cycle: synced to dynamic sprint <see cref="ComputeStanceDuty"/> for crisp heel-strike and explosive toe-off plantarflexion!</summary>
    public static float EvaluateAnklePitch(float limbPhase, float strideAmount, float runIntensity, float crouch, float sideSign = 1f, float idleLeadSign = 1f)
    {
        float lead = idleLeadSign < 0f ? -1f : 1f;
        bool isLeadLeg = (sideSign * lead) > 0f;
        // In asymmetric half-kneel idle crouch: lead foot stays flat (0°), rear foot stands vertically up on its toes (+64°)!
        float idleCrouchAnkle = (isLeadLeg ? 0f : 64f) * Deg * Math.Clamp(crouch, 0f, 1f);
        if (strideAmount <= 1e-4f) return idleCrouchAnkle;
        float p = Wrap01(limbPhase);
        float run = Math.Clamp(runIntensity, 0f, 1f) * (1f - Math.Clamp(crouch, 0f, 1f));
        float duty = ComputeStanceDuty(runIntensity, crouch);

        float pitch;
        if (p < duty * 0.24f)
        {
            // Crisp Walk heel-strike (-21° dorsiflexion) transitioning smoothly to midfoot strike (-6°) in Sprint!
            float t = Smooth01(p / MathF.Max(0.02f, duty * 0.24f));
            float strikeAngle = float.Lerp(-21f * Deg, -6f * Deg, run);
            pitch = float.Lerp(strikeAngle, 0f, t);
        }
        else if (p < duty * 0.70f)
        {
            float t = (p - duty * 0.24f) / MathF.Max(0.02f, duty * 0.46f);
            pitch = -5f * Deg * t - 10f * Deg * crouch;
        }
        else if (p < duty + 0.14f)
        {
            // Explosive toe-off & early butt-kick plantarflexion (+28° walk -> +54° full sprint aligning foot along folded shin!)
            float t = Smooth01((p - duty * 0.70f) / MathF.Max(0.04f, duty * 0.30f + 0.14f));
            float pushOff = (28f + 26f * run + 5f * crouch) * Deg;
            pitch = float.Lerp(-5f * Deg, pushOff, t);
        }
        else if (p < 0.86f)
        {
            // Dorsiflex foot neatly under the raised knee during forward swing!
            float t = Smooth01((p - (duty + 0.14f)) / MathF.Max(0.05f, 0.86f - (duty + 0.14f)));
            float pushOff = (28f + 26f * run + 5f * crouch) * Deg;
            pitch = float.Lerp(pushOff, -16f * Deg, t);
        }
        else
        {
            float t = Smooth01((p - 0.86f) / 0.14f);
            float strikeAngle = float.Lerp(-21f * Deg, -6f * Deg, run);
            pitch = float.Lerp(-16f * Deg, strikeAngle, t);
        }

        return float.Lerp(idleCrouchAnkle, pitch, strideAmount);
    }
}

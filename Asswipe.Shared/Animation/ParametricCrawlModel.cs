using System.Numerics;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the purely parametric crawling model (Front Leopard/Low Crawl &amp; Supine Back Crawl).</summary>
public struct ParametricCrawlInput
{
    /// <summary>Crawl cycle phase in [0, 1). Contralateral pairing: Left Arm + Right Leg at Phase; Right Arm + Left Leg at Phase + 0.5.</summary>
    public float Phase;
    /// <summary>0 stationary .. 1 active crawling stride.</summary>
    public float StrideAmount;
    /// <summary>0 = prone Front Crawl (elbows &amp; knees), 0.5 = MGSV 50/50 side-lying, 1 = supine Back Crawl (face-up).</summary>
    public float SupineBlend;
    /// <summary>True when aiming down sights (MGSV crawl ADS): lower body stays anchored while upper torso aims &amp; rolls prone/side/supine.</summary>
    public bool Aiming;
    /// <summary>Signed aim yaw relative to anchored crawl facing (rad, -PI..+PI): 0 = ahead, +-PI/2 = sides, +-PI = behind (supine).</summary>
    public float AimYawRad;
    /// <summary>True during MGSV ADS lateral ground barrel roll (rolls longitudinally around spine axis across floor).</summary>
    public bool BarrelRolling;
    /// <summary>Normalized 0..1 progress through MGSV lateral barrel roll.</summary>
    public float BarrelRollPhase;
    /// <summary>+1 rolling right, -1 rolling left.</summary>
    public float BarrelRollDir;
    /// <summary>Start &amp; end supine states (0 = Prone, 1 = Supine) for barrel roll (same = 360° roll, opposite = 180° roll).</summary>
    public float BarrelStartSupine;
    public float BarrelEndSupine;
    /// <summary>True if the left leg is intact (false suppresses leg drive for amputee crawl).</summary>
    public bool HasLeftLeg;
    /// <summary>True if the right leg is intact.</summary>
    public bool HasRightLeg;
    /// <summary>0 = active lifted ladder-crawl posture; 1 = stopped flat settle (hips drop first, then chest).</summary>
    public float SettleBlend;
    /// <summary>0 = head inline scanning ahead; 1 = context hide pressing head flat onto forearms/ground.</summary>
    public float HeadDownBlend;
    /// <summary>0 = active fast MGSV ladder crawl (lifted 0.27 m tabletop); 1 = Walk Crawl (ultra-low silent belly-hugging stealth creep!).</summary>
    public float SlowCrawlBlend;
    /// <summary>Which leg leads/cocks in prone "chicken-leg" &amp; supine idle (+1 = Left leg cocked, -1 = Right leg cocked; 0 defaults to +1).</summary>
    public float IdleLeadSign;
}

/// <summary>Explicit character-space contact &amp; mid-joint positions for one crawling limb.</summary>
public readonly record struct CrawlLimbTargets(
    Vector3 MidJoint,      // Elbow (for arm) or Knee (for leg) in character space
    Vector3 EndEffector,   // Hand (for arm) or Foot/Heel (for leg) in character space
    Vector3 PoleHint,      // Anatomical bend pole hint
    bool MidGrounded,      // True when elbow/knee is bearing weight on the ground
    bool EndGrounded);     // True when forearm/hand or heel/foot is planted on the ground

/// <summary>Complete character-space crawl posture for Front Crawl (elbows &amp; knees) and Back Crawl (supine elbows/hands &amp; knees/heels).</summary>
public struct ParametricCrawlSample
{
    // Pelvis / root transform in character space (+X left, +Y up, +Z forward, Y=0 ground)
    public float HipHeight;
    public float HipLateralX;
    /// <summary>Longitudinal spine roll applied BEFORE trunk pitch: 0 = prone (belly down), +-PI/2 = 50/50 side-lying, +-PI = supine (belly up). Head ALWAYS stays at +Z and feet at -Z!</summary>
    public float SpineRollRad;
    public float TrunkPitchRad;      // +X: ~+76 deg prone, ~+66 deg supine (head ALWAYS at +Z, never swaps with feet!)
    public float TrunkRollRad;       // +Z: hip rock
    public float TrunkYawRad;        // +Y: pelvic counter-twist

    // Spine, chest, neck (radians, character space)
    public float SpinePitchRad;
    public float SpineLateralRad;    // Serpentine S-wave lateral flexion (front crawl) / shoulder rock (back crawl)
    public float SpineYawRad;
    public float ChestPitchRad;
    public float ChestLateralRad;
    public float NeckPitchRad;       // Front: lift head up (-X); Back: tuck chin forward (+X)

    // Explicit elbow+hand and knee+foot targets (relative to live shoulder/hip anchors in Z, absolute in X/Y)
    public CrawlLimbTargets LeftArm;
    public CrawlLimbTargets RightArm;
    public CrawlLimbTargets LeftLeg;
    public CrawlLimbTargets RightLeg;
    public bool DriveLeftLeg;
    public bool DriveRightLeg;
    public bool UseEndIkForLegs;     // Front crawl places exact frog-drawn knee directly; Back crawl places grounded heel + high knee pole
}

/// <summary>
/// Purely procedural, zero-keyframe crawling biomechanics engine supporting:
/// <list type="bullet">
/// <item><b>Front Crawl (Leopard / Low Crawl)</b>: prone posture with explicit contralateral <b>elbow-on-ground</b> pulls,
/// <b>frog-drawn knee-on-ground</b> abduction/push drives, and serpentine spinal S-wave lateral flexion.</item>
/// <item><b>Back Crawl (Supine Scuttle)</b>: face-up propped posture with explicit contralateral <b>rear elbow/forearm</b>
/// ground props and <b>elevated bent-knee heel drives</b> with dynamic hip bridging and chin-tucked forward gaze.</item>
/// </list>
/// </summary>
public static class ParametricCrawlModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smooth01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Evaluates Front Crawl, Back Crawl, MGSV ADS upper-body prone/side/supine aiming, or MGSV lateral barrel roll.</summary>
    public static ParametricCrawlSample Evaluate(in ParametricCrawlInput input, Vector3 leftShoulderAnchor, Vector3 rightShoulderAnchor, Vector3 leftHipAnchor, Vector3 rightHipAnchor)
    {
        if (input.BarrelRolling)
            return EvaluateMgsvBarrelRoll(in input, leftShoulderAnchor, rightShoulderAnchor, leftHipAnchor, rightHipAnchor);

        if (input.Aiming)
            return EvaluateMgsvProneAim(in input, leftShoulderAnchor, rightShoulderAnchor, leftHipAnchor, rightHipAnchor);

        float phase = ParametricGaitModel.Wrap01(input.Phase);
        float stride = Math.Clamp(float.IsFinite(input.StrideAmount) ? input.StrideAmount : 0f, 0f, 1f);
        float supine = Smooth01(Math.Clamp(float.IsFinite(input.SupineBlend) ? input.SupineBlend : 0f, 0f, 1f));
        float leadSign = input.IdleLeadSign < 0f ? -1f : 1f;

        var front = EvaluateFront(phase, stride, leftShoulderAnchor, rightShoulderAnchor, leftHipAnchor, rightHipAnchor, input.HasLeftLeg, input.HasRightLeg, input.SettleBlend, input.HeadDownBlend, input.SlowCrawlBlend, leadSign);
        if (supine <= 1e-4f) return front;

        var back = EvaluateBack(phase, stride, leftShoulderAnchor, rightShoulderAnchor, leftHipAnchor, rightHipAnchor, input.HasLeftLeg, input.HasRightLeg, leadSign);
        if (supine >= 1f - 1e-4f) return back;

        return LerpSample(in front, in back, supine);
    }

    /// <summary>
    /// MGSV Prone/Side/Supine ADS Aiming:
    /// lower body stays anchored to crawl facing while the upper torso rotates smoothly toward <see cref="ParametricCrawlInput.AimYawRad"/>:
    /// 0°..40° = Prone face-down, ~90° = 50/50 side-lying on hip/elbow, ~135°..180° = full Supine face-up aiming between feet!
    /// </summary>
    public static ParametricCrawlSample EvaluateMgsvProneAim(
        in ParametricCrawlInput input,
        Vector3 leftShoulder, Vector3 rightShoulder, Vector3 leftHip, Vector3 rightHip)
    {
        float relAim = float.IsFinite(input.AimYawRad) ? input.AimYawRad : 0f;
        float absDeg = MathF.Abs(relAim) * (180f / MathF.PI);
        float sideSign = relAim >= 0f ? 1f : -1f; // +1 aiming LEFT (+X/+Yaw), -1 aiming RIGHT (-X/-Yaw)
        float supine = Math.Clamp(input.SupineBlend, 0f, 1f);

        // Longitudinal spine roll keeps the head at +Z and feet at -Z ALWAYS: 0° prone -> ±90° side-lying (50/50) -> ±180° supine!
        float bodyRoll = sideSign * (supine * MathF.PI);
        // Upper torso absorbs the residual aim yaw without spinning the anchored legs!
        float aimTwist = Math.Clamp(relAim * (1f - 0.55f * supine), -0.95f, 0.95f);
        float sideFactor = MathF.Sin(supine * MathF.PI); // Peaks at 1.0 right at 50/50 side-lying!

        // Spine props upper chest gently off the ground when aiming forward or supine; stabilizes laterally on side-lying.
        // Note: when supine (SpineRoll = ±PI), NEGATIVE character-space X pitches the chest/head UP off the ground looking forward!
        float hipH = float.Lerp(0.155f, 0.185f, sideFactor);
        float trunkPitch = float.Lerp(80f, 82f, supine) * Deg;
        float spinePitch = (-12f * (1f - supine) - 8f * supine) * Deg;
        float chestPitch = (-10f * (1f - supine) - 10f * supine) * Deg;
        float neckPitch = (-42f * (1f - supine) - 30f * supine) * Deg;

        // Aim direction in character-local space (+X left, +Z forward)
        Vector3 aimDir = new(MathF.Sin(relAim), 0f, MathF.Cos(relAim));
        Vector3 aimRight = new(-MathF.Cos(relAim), 0f, MathF.Sin(relAim));

        // Elbows brace cleanly on the ground supporting an athletic two-hand ADS sight picture along aimDir!
        Vector3 chestMid = new(0f, 0.28f + 0.05f * sideFactor, 0.22f * (1f - 0.45f * supine));
        Vector3 elbowL = chestMid + aimDir * 0.22f - aimRight * 0.20f + new Vector3(0f, -0.18f, 0f);
        Vector3 elbowR = chestMid + aimDir * 0.22f + aimRight * 0.20f + new Vector3(0f, -0.18f, 0f);
        elbowL.Y = MathF.Max(0.075f, elbowL.Y);
        elbowR.Y = MathF.Max(0.075f, elbowR.Y);

        Vector3 handL = chestMid + aimDir * 0.42f - aimRight * 0.06f + new Vector3(0f, 0.06f, 0f);
        Vector3 handR = chestMid + aimDir * 0.34f + aimRight * 0.05f + new Vector3(0f, 0.04f, 0f);

        // Rotate legs WITH the pelvis longitudinal SpineRoll + TrunkPitch quaternion so Left leg ALWAYS stays on
        // thigh.L's anatomical side and Right leg ALWAYS stays on thigh.R's anatomical side (0° prone -> 90° side -> 180° supine: ZERO crossing!).
        Quaternion bodyRot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, bodyRoll),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, trunkPitch)));
        Vector3 hipOrigin = new(0f, hipH, 0f);
        Vector3 LegToBody(Vector3 standingLocal, float minY)
        {
            Vector3 p = hipOrigin + Vector3.Transform(standingLocal, bodyRot);
            p.Y = MathF.Max(minY, p.Y);
            return p;
        }
        Vector3 PoleToBody(Vector3 standingDir) => Vector3.Normalize(Vector3.Transform(standingDir, bodyRot));

        // Standing-local leg geometry (+X anatomical left, -Y down toward feet -> -Z after pitch, +Z anterior kneecap -> bends UP when supine!):
        // Opens smoothly into a wider V-split with elevated knees when supine so the weapon aims cleanly between the feet!
        float split = 0.15f + 0.14f * supine;
        float kneeAntZ = 0.04f + 0.28f * supine + 0.12f * sideFactor;
        float footAntZ = -0.02f + 0.06f * supine;
        // Subtle natural stagger while side-lying (top leg bends slightly more forward for grounded stability)
        float staggerL = sideFactor * (sideSign > 0f ? 0.08f : -0.02f);
        float staggerR = sideFactor * (sideSign < 0f ? 0.08f : -0.02f);

        Vector3 kneeL = LegToBody(new Vector3( split, -0.36f, kneeAntZ + staggerL), minY: 0.085f);
        Vector3 kneeR = LegToBody(new Vector3(-split, -0.36f, kneeAntZ + staggerR), minY: 0.085f);
        Vector3 footL = LegToBody(new Vector3( split + 0.05f, -0.74f, footAntZ + staggerL * 0.5f), minY: 0.075f);
        Vector3 footR = LegToBody(new Vector3(-(split + 0.05f), -0.74f, footAntZ + staggerR * 0.5f), minY: 0.075f);

        Vector3 legPoleL = PoleToBody(new Vector3( 0.30f, 0.12f, 0.94f));
        Vector3 legPoleR = PoleToBody(new Vector3(-0.30f, 0.12f, 0.94f));

        return new ParametricCrawlSample
        {
            HipHeight = hipH,
            HipLateralX = 0f,
            SpineRollRad = bodyRoll,
            TrunkPitchRad = trunkPitch,
            TrunkRollRad = 0f,
            TrunkYawRad = aimTwist * 0.22f,
            SpinePitchRad = spinePitch,
            SpineLateralRad = sideSign * 14f * Deg * sideFactor,
            SpineYawRad = aimTwist * 0.42f,
            ChestPitchRad = chestPitch,
            ChestLateralRad = -sideSign * 8f * Deg * sideFactor,
            NeckPitchRad = neckPitch,
            LeftArm = new CrawlLimbTargets(elbowL, handL, Vector3.Normalize(new Vector3(0.65f, -0.45f, -0.60f)), MidGrounded: true, EndGrounded: false),
            RightArm = new CrawlLimbTargets(elbowR, handR, Vector3.Normalize(new Vector3(-0.65f, -0.45f, -0.60f)), MidGrounded: true, EndGrounded: false),
            LeftLeg = new CrawlLimbTargets(kneeL, footL, legPoleL, MidGrounded: supine < 0.4f, EndGrounded: true),
            RightLeg = new CrawlLimbTargets(kneeR, footR, legPoleR, MidGrounded: supine < 0.4f, EndGrounded: true),
            DriveLeftLeg = input.HasLeftLeg,
            DriveRightLeg = input.HasRightLeg,
            UseEndIkForLegs = false,
        };
    }

    /// <summary>
    /// MGSV Lateral Ground Barrel Roll (ADS + A/D while crawling):
    /// rolls smoothly 180° (Prone &lt;-&gt; Supine) or 360° (same stance) around the longitudinal spine axis with tucked elbows &amp; aligned legs!
    /// </summary>
    public static ParametricCrawlSample EvaluateMgsvBarrelRoll(
        in ParametricCrawlInput input,
        Vector3 leftShoulder, Vector3 rightShoulder, Vector3 leftHip, Vector3 rightHip)
    {
        float u = Smooth01(Math.Clamp(input.BarrelRollPhase, 0f, 1f));
        float dir = input.BarrelRollDir >= 0f ? 1f : -1f; // +1 rolling RIGHT (-X), -1 rolling LEFT (+X)
        float startAng = input.BarrelStartSupine >= 0.5f ? MathF.PI : 0f;
        bool flipStance = MathF.Abs(input.BarrelEndSupine - input.BarrelStartSupine) > 0.5f;
        float sweep = flipStance ? MathF.PI : MathF.Tau; // 180° to stop on opposite face, 360° to return to same face!
        float rollAngle = startAng + dir * sweep * u;

        float midBell = MathF.Sin(u * MathF.PI);
        float hipH = 0.20f + 0.055f * midBell; // Torso radius lift rolling over shoulder/ribcage!
        float pitchRad = 84f * Deg;

        // Rotate ALL limbs WITH the rolling body using the EXACT same longitudinal SpineRoll + Pitch quaternion!
        // This guarantees left arm stays on left side of chest, right arm on right, and legs never cross inside the body!
        Quaternion bodyRot = Quaternion.Normalize(Quaternion.Concatenate(
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, rollAngle),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRad)));
        Vector3 hipOrigin = new(0f, hipH, 0f);
        Vector3 ToBody(Vector3 standingLocal)
        {
            Vector3 p = hipOrigin + Vector3.Transform(standingLocal, bodyRot);
            p.Y = MathF.Max(0.055f, p.Y);
            return p;
        }
        Vector3 PoleToBody(Vector3 standingDir) => Vector3.Normalize(Vector3.Transform(standingDir, bodyRot));

        // Standing-frame compact tucked pose relative to hips (+X left, +Y toward head, +Z chest-front):
        // Hands tucked compactly in front of chest; knees & feet aligned cleanly below hips!
        Vector3 elbowL = ToBody(new Vector3( 0.24f,  0.30f,  0.14f));
        Vector3 elbowR = ToBody(new Vector3(-0.24f,  0.30f,  0.14f));
        Vector3 handL  = ToBody(new Vector3( 0.11f,  0.46f,  0.22f));
        Vector3 handR  = ToBody(new Vector3(-0.11f,  0.46f,  0.22f));

        Vector3 kneeL  = ToBody(new Vector3( 0.12f, -0.38f,  0.08f));
        Vector3 kneeR  = ToBody(new Vector3(-0.12f, -0.38f,  0.08f));
        Vector3 footL  = ToBody(new Vector3( 0.11f, -0.78f,  0.02f));
        Vector3 footR  = ToBody(new Vector3(-0.11f, -0.78f,  0.02f));

        Vector3 armPoleL = PoleToBody(new Vector3( 0.70f, -0.25f, -0.66f));
        Vector3 armPoleR = PoleToBody(new Vector3(-0.70f, -0.25f, -0.66f));
        Vector3 legPoleL = PoleToBody(new Vector3( 0.25f,  0.15f,  0.95f));
        Vector3 legPoleR = PoleToBody(new Vector3(-0.25f,  0.15f,  0.95f));

        return new ParametricCrawlSample
        {
            HipHeight = hipH,
            HipLateralX = 0f,
            SpineRollRad = rollAngle,
            TrunkPitchRad = pitchRad,
            TrunkRollRad = 0f,
            TrunkYawRad = 0f,
            SpinePitchRad = 6f * Deg * midBell,
            SpineLateralRad = 0f,
            SpineYawRad = 0f,
            ChestPitchRad = 6f * Deg * midBell,
            ChestLateralRad = 0f,
            NeckPitchRad = -18f * Deg,
            LeftArm = new CrawlLimbTargets(elbowL, handL, armPoleL, MidGrounded: false, EndGrounded: false),
            RightArm = new CrawlLimbTargets(elbowR, handR, armPoleR, MidGrounded: false, EndGrounded: false),
            LeftLeg = new CrawlLimbTargets(kneeL, footL, legPoleL, MidGrounded: false, EndGrounded: false),
            RightLeg = new CrawlLimbTargets(kneeR, footR, legPoleR, MidGrounded: false, EndGrounded: false),
            DriveLeftLeg = input.HasLeftLeg,
            DriveRightLeg = input.HasRightLeg,
            UseEndIkForLegs = false,
        };
    }

    /// <summary>
    /// MGSV-Style Low Ladder Crawl (Image 2):
    /// Head and spine form nearly a straight horizontal line; body lifts JUST enough while moving so bent arms sweep
    /// underneath the chest in a horizontal ladder-climbing pull (forward or backward); when stopped, hips slowly drop
    /// flat first, and context HeadDown presses the head completely flat onto the forearms/ground to hide!
    /// </summary>
    public static ParametricCrawlSample EvaluateFront(
        float phase, float stride,
        Vector3 leftShoulder, Vector3 rightShoulder, Vector3 leftHip, Vector3 rightHip,
        bool hasLeftLeg, bool hasRightLeg, float settleBlend = 0f, float headDownBlend = 0f, float slowCrawlBlend = 0f, float idleLeadSign = 1f)
    {
        float theta = phase * MathF.Tau;
        float cosT = MathF.Cos(theta);
        float sinT = MathF.Sin(theta);
        float settle = Smooth01(Math.Clamp(settleBlend, 0f, 1f)) * (1f - Math.Clamp(stride, 0f, 1f));
        float headDown = Smooth01(Math.Clamp(headDownBlend, 0f, 1f)) * (1f - Math.Clamp(stride, 0f, 1f));
        float slow = Smooth01(Math.Clamp(slowCrawlBlend, 0f, 1f));
        float lead = idleLeadSign < 0f ? -1f : 1f;
        float idleWeight = 1f - Math.Clamp(stride, 0f, 1f);
        // Two-stage drop when stopping: hips settle FIRST (0..0.72), chest/head finish settling smoothly after!
        float hipDropT = Smooth01(settle * 1.38f);

        // Subtle serpentine spine S-wave (restrained in Walk Crawl, dynamic in active Fast Crawl!)
        float sWave = MathF.Sin(theta + 0.35f * MathF.PI) * stride;

        // Distinct heights & profiles for the 2 crawl animations:
        // - Fast Crawl (slow=0, media_1798701665977_b03a56a1.jpg): lifted ~0.27 m tabletop bridge so arms sweep underneath chest!
        // - Walk Crawl (slow=1, Alt stealth creep): ultra-low ~0.16 m belly-hugging creep with wide silent elbows & frog-drag knees!
        float movingHipBase = float.Lerp(0.268f, 0.160f, slow);
        float activeLift = float.Lerp(movingHipBase, 0.135f, hipDropT);
        float hipH = activeLift + float.Lerp(0.015f, 0.006f, slow) * MathF.Abs(sinT) * stride - 0.012f * headDown;

        float trunkPitch = float.Lerp(float.Lerp(84.8f, 88.2f, slow), 88.5f, settle) * Deg + 1.5f * Deg * headDown;
        float spinePitch = float.Lerp(float.Lerp(-2.5f, -0.8f, slow), -2.0f, settle) * Deg;
        float chestPitch = float.Lerp(float.Lerp(-2.5f, -0.8f, slow), -3.5f, settle) * Deg + 6.0f * Deg * headDown;
        float neckPitch = float.Lerp(float.Lerp(-15f, -10f, slow), -12f, settle) * Deg + 22f * Deg * headDown;

        // Subtle natural hip roll (~6°) & slight lumbar curve toward the cocked "chicken leg" when stopped in prone idle!
        float chickenHipRoll = -lead * 6.5f * Deg * idleWeight;
        float chickenHipYaw = lead * 5.0f * Deg * idleWeight;
        float chickenSpineLat = -lead * 4.5f * Deg * idleWeight;

        var sample = new ParametricCrawlSample
        {
            HipHeight = hipH,
            HipLateralX = float.Lerp(0.024f, 0.012f, slow) * sinT * stride - lead * 0.018f * idleWeight,
            TrunkPitchRad = trunkPitch,
            TrunkRollRad = float.Lerp(9.5f, 4.5f, slow) * Deg * sinT * stride + chickenHipRoll,
            TrunkYawRad = float.Lerp(8.0f, 4.0f, slow) * Deg * cosT * stride + chickenHipYaw,

            SpinePitchRad = spinePitch,
            SpineLateralRad = float.Lerp(10.0f, 5.5f, slow) * Deg * sWave + chickenSpineLat,
            SpineYawRad = -float.Lerp(5.8f, 3.0f, slow) * Deg * cosT * stride - chickenHipYaw * 0.65f,
            ChestPitchRad = chestPitch,
            ChestLateralRad = -float.Lerp(5.8f, 3.0f, slow) * Deg * sWave - chickenSpineLat * 0.65f,
            NeckPitchRad = neckPitch,

            LeftArm = EvaluateFrontArm(side: 1f, leftShoulder, phase, stride, settle, headDown, slow, lead),
            RightArm = EvaluateFrontArm(side: -1f, rightShoulder, ParametricGaitModel.Wrap01(phase + 0.5f), stride, settle, headDown, slow, lead),
            // Contralateral legs: Right Leg shares Left Arm's phase; Left Leg shares Right Arm's phase!
            RightLeg = EvaluateFrontLeg(side: -1f, rightHip, phase, stride, settle, slow, lead),
            LeftLeg = EvaluateFrontLeg(side: 1f, leftHip, ParametricGaitModel.Wrap01(phase + 0.5f), stride, settle, slow, lead),

            DriveLeftLeg = hasLeftLeg,
            DriveRightLeg = hasRightLeg,
            UseEndIkForLegs = false,
        };

        return sample;
    }

    private static CrawlLimbTargets EvaluateFrontArm(float side, Vector3 shoulder, float limbPhase, float stride, float settle, float headDown, float slow, float leadSign = 1f)
    {
        float p = ParametricGaitModel.Wrap01(limbPhase);
        // Contralateral arm rests slightly further forward on the opposite side of the cocked "chicken leg"!
        bool isForwardRestArm = (side * leadSign) < 0f;
        // Fast Crawl (slow=0): elbows tuck tightly UNDERNEATH lifted chest (±0.165 m) with long brisk ladder reach (+0.29..-0.15 m)!
        // Walk Crawl (slow=1): elbows spread wider & flat (±0.245 m) creeping silently along floor (+0.20..-0.09 m, tiny 3.2 cm lift)!
        float zFront = shoulder.Z + float.Lerp(0.29f, 0.20f, slow);
        float zBack = shoulder.Z - float.Lerp(0.15f, 0.09f, slow);
        float zRest = shoulder.Z + (isForwardRestArm ? 0.14f : 0.05f) + 0.04f * headDown;
        float elbBaseX = float.Lerp(0.165f, 0.245f, slow);
        float handBaseX = float.Lerp(0.095f, 0.145f, slow);
        float elbBaseY = float.Lerp(0.068f, 0.056f, slow);
        float swingLift = float.Lerp(0.078f, 0.032f, slow);

        float elbowZ, elbowX, elbowY;
        float handZ, handX, handY;
        bool grounded;

        if (p < 0.5f)
        {
            float t = p * 2f;
            elbowZ = float.Lerp(zFront, zBack, t);
            elbowX = side * (elbBaseX + 0.018f * MathF.Sin(t * MathF.PI));
            elbowY = elbBaseY;
            handZ = elbowZ + float.Lerp(0.23f, 0.21f, slow);
            handX = side * handBaseX;
            handY = float.Lerp(0.052f, 0.046f, slow);
            grounded = true;
        }
        else
        {
            float t = (p - 0.5f) * 2f;
            float s = Smooth01(t);
            float arc = MathF.Sin(t * MathF.PI);
            elbowZ = float.Lerp(zBack, zFront, s);
            elbowX = side * (elbBaseX + float.Lerp(0.035f, 0.022f, slow) * arc);
            elbowY = elbBaseY + swingLift * arc;
            handZ = elbowZ + float.Lerp(0.22f, 0.20f, slow);
            handX = side * (handBaseX + 0.018f * arc);
            handY = float.Lerp(0.052f, 0.046f, slow) + (swingLift + 0.008f) * arc;
            grounded = false;
        }

        float restElbowX = side * float.Lerp(0.21f, 0.26f, MathF.Max(settle, slow));
        float restHandX = side * float.Lerp(0.10f, 0.065f, headDown);
        Vector3 restElbow = new(restElbowX, float.Lerp(0.072f, 0.056f, MathF.Max(settle, slow)), zRest);
        Vector3 restHand = new(restHandX, float.Lerp(0.055f, 0.046f, headDown), zRest + (isForwardRestArm ? 0.22f : 0.20f));
        Vector3 elbow = Vector3.Lerp(restElbow, new Vector3(elbowX, elbowY, elbowZ), stride);
        Vector3 hand = Vector3.Lerp(restHand, new Vector3(handX, handY, handZ), stride);
        Vector3 pole = Vector3.Normalize(new Vector3(side * float.Lerp(0.72f, 0.86f, slow), 0.10f, -float.Lerp(0.68f, 0.48f, slow)));

        return new CrawlLimbTargets(elbow, hand, pole, grounded || stride < 0.05f, grounded || stride < 0.05f);
    }

    private static CrawlLimbTargets EvaluateFrontLeg(float side, Vector3 hip, float limbPhase, float stride, float settle, float slow, float leadSign = 1f)
    {
        float p = ParametricGaitModel.Wrap01(limbPhase);
        // Dynamic MGSV "chicken-leg" prone idle: the leading leg (side * leadSign > 0) stays cocked outward with knee
        // drawn up beside the hip on the ground, while the trailing leg rests loosely behind with a natural athletic bend!
        bool isChickenLeg = (side * leadSign) > 0f;
        // Fast Crawl (slow=0): drawing knee pulls WAY forward under lifted hip (+0.29 m, narrow ±0.20 m) + forceful upright toe push!
        // Walk Crawl (slow=1): wide flat low-profile leopard frog-drag (+0.18 m, wide ±0.265 m, low 0.082 m height) hugging floor!
        float kneeFrontZ = hip.Z + float.Lerp(0.29f, 0.18f, slow);
        float kneeBackZ = hip.Z - float.Lerp(0.37f, 0.34f, slow);
        float kneeFrontX = float.Lerp(0.20f, 0.265f, slow);
        float kneeBackX = float.Lerp(0.130f, 0.165f, slow);
        float kneeLowY = float.Lerp(0.132f, 0.115f, slow);
        float kneeHighY = float.Lerp(0.155f, 0.128f, slow);
        float footBaseY = float.Lerp(0.112f, 0.095f, slow);

        float kneeZ, kneeX, kneeY;
        float footZ, footX, footY;
        bool grounded;

        if (p < 0.5f)
        {
            float t = p * 2f;
            float s = Smooth01(t);
            kneeZ = float.Lerp(kneeFrontZ, kneeBackZ, t);
            kneeX = side * float.Lerp(kneeFrontX, kneeBackX, s);
            kneeY = float.Lerp(kneeLowY, kneeHighY, s);
            footZ = kneeZ - float.Lerp(0.34f, 0.42f, s);
            footX = side * float.Lerp(float.Lerp(0.165f, 0.220f, slow), float.Lerp(0.120f, 0.155f, slow), s);
            footY = float.Lerp(footBaseY, footBaseY + 0.004f, s);
            grounded = true;
        }
        else
        {
            float t = (p - 0.5f) * 2f;
            float s = Smooth01(t);
            float arc = MathF.Sin(t * MathF.PI);
            kneeZ = float.Lerp(kneeBackZ, kneeFrontZ, s);
            kneeX = side * (float.Lerp(kneeBackX, kneeFrontX, s) + float.Lerp(0.030f, 0.045f, slow) * arc);
            kneeY = float.Lerp(kneeHighY, kneeLowY, s) + float.Lerp(0.035f, 0.018f, slow) * arc;
            footZ = kneeZ - float.Lerp(0.42f, 0.34f, s);
            footX = side * (float.Lerp(float.Lerp(0.120f, 0.155f, slow), float.Lerp(0.165f, 0.220f, slow), s) + 0.035f * arc);
            footY = footBaseY + float.Lerp(0.035f, 0.018f, slow) * arc;
            grounded = false;
        }

        // Prone idle leg targets:
        // - Chicken leg (lead): knee drawn forward/outward beside hip (+0.14 -> +0.09 m Z as settled, ±0.32 m X, cleanly above floor!)
        //   with ankle tucked cleanly inward/behind so the thigh-shin forms a dynamic bent tactical "chicken wing"!
        // - Trailing leg: relaxed slight outward splay & gentle soft knee bend (never rigid parallel sticks!).
        Vector3 restKnee = isChickenLeg
            ? new Vector3(side * float.Lerp(0.31f, 0.33f, settle), 0.118f, hip.Z + float.Lerp(0.14f, 0.08f, settle))
            : new Vector3(side * float.Lerp(0.17f, 0.18f, settle), 0.105f, hip.Z - float.Lerp(0.34f, 0.36f, settle));
        Vector3 restFoot = isChickenLeg
            ? new Vector3(side * float.Lerp(0.16f, 0.17f, settle), 0.092f, restKnee.Z - 0.38f)
            : new Vector3(side * float.Lerp(0.21f, 0.23f, settle), 0.092f, restKnee.Z - 0.40f);
        Vector3 knee = Vector3.Lerp(restKnee, new Vector3(kneeX, kneeY, kneeZ), stride);
        Vector3 foot = Vector3.Lerp(restFoot, new Vector3(footX, footY, footZ), stride);
        Vector3 pole = Vector3.Normalize(new Vector3(side * float.Lerp(0.84f, 0.92f, isChickenLeg ? 1f : slow), 0.08f, float.Lerp(0.52f, 0.38f, isChickenLeg ? 1f : slow)));

        return new CrawlLimbTargets(knee, foot, pole, grounded || stride < 0.05f, grounded || stride < 0.05f);
    }

    /// <summary>
    /// Supine / Back-Prone (MGSV Face-Up):
    /// Back, shoulder blades, and hips lie LOW AND GROUNDED on the dirt (zero floating crab-bridge!), with chin
    /// tucked forward (-X in character space after SpineRoll=PI!) looking over the knees, one knee bent up higher
    /// (mirrored by <paramref name="idleLeadSign"/>), and elbows/forearms resting naturally beside the ribs!
    /// </summary>
    public static ParametricCrawlSample EvaluateBack(
        float phase, float stride,
        Vector3 leftShoulder, Vector3 rightShoulder, Vector3 leftHip, Vector3 rightHip,
        bool hasLeftLeg, bool hasRightLeg, float idleLeadSign = 1f)
    {
        float theta = phase * MathF.Tau;
        float cosT = MathF.Cos(theta);
        float sinT = MathF.Sin(theta);
        float lead = idleLeadSign < 0f ? -1f : 1f;

        // Subtle glute lift only during active heel-push scuttling; flat & solidly grounded when idle!
        float bridgeLift = 0.018f * stride * (0.5f + 0.5f * MathF.Abs(sinT));

        var sample = new ParametricCrawlSample
        {
            HipHeight = 0.125f + bridgeLift,
            HipLateralX = 0.018f * sinT * stride,
            SpineRollRad = MathF.PI,                       // Rolled 180° onto back: HEAD STAYS AT +Z, FEET STAY AT -Z!
            TrunkPitchRad = float.Lerp(87.5f, 82.0f, stride) * Deg, // Back lies FLAT & GROUNDED on the dirt (never a floating crab-bridge!)
            TrunkRollRad = -6.0f * Deg * sinT * stride,
            TrunkYawRad = 5.5f * Deg * cosT * stride,

            // CRITICAL SIGN: after SpineRollRad = PI, NEGATIVE character-space X curls the shoulders & chin UP off the ground
            // looking forward over the torso/knees (positive X would arch the spine downward into an exorcist bridge!).
            SpinePitchRad = float.Lerp(-3.0f, -6.5f, stride) * Deg,
            SpineLateralRad = 5.0f * Deg * sinT * stride,
            SpineYawRad = -6.0f * Deg * cosT * stride,
            ChestPitchRad = float.Lerp(-6.0f, -9.5f, stride) * Deg,
            ChestLateralRad = -3.5f * Deg * sinT * stride,
            NeckPitchRad = float.Lerp(-24.0f, -28.0f, stride) * Deg, // Chin tucked gently UP looking forward past knees!

            LeftArm = EvaluateBackArm(side: 1f, leftShoulder, phase, stride, lead),
            RightArm = EvaluateBackArm(side: -1f, rightShoulder, ParametricGaitModel.Wrap01(phase + 0.5f), stride, lead),
            // Contralateral pairing: Right Heel drives with Left Elbow; Left Heel drives with Right Elbow.
            RightLeg = EvaluateBackLeg(side: -1f, rightHip, phase, stride, lead),
            LeftLeg = EvaluateBackLeg(side: 1f, leftHip, ParametricGaitModel.Wrap01(phase + 0.5f), stride, lead),

            DriveLeftLeg = hasLeftLeg,
            DriveRightLeg = hasRightLeg,
            UseEndIkForLegs = true, // Exact grounded heel target + elevated upward knee pole!
        };

        return sample;
    }

    private static CrawlLimbTargets EvaluateBackArm(float side, Vector3 shoulder, float limbPhase, float stride, float leadSign = 1f)
    {
        float p = ParametricGaitModel.Wrap01(limbPhase);
        // Shoulders remain at +Z (zero head<->feet swap!); elbows rest grounded beside the ribs/shoulders.
        // Because SpineRollRad = PI flips character-local left/right on the back, mirror X by -side so left arm stays on its anatomical side!
        float xSign = -side;
        bool isLeadSide = (side * leadSign) > 0f;
        float zFront = shoulder.Z + 0.04f;
        float zBack = shoulder.Z - 0.16f;
        float zRest = shoulder.Z - (isLeadSide ? 0.10f : 0.16f);

        float elbowZ, elbowX, elbowY;
        float handZ, handX, handY;
        bool grounded;

        if (p < 0.5f)
        {
            float t = p * 2f;
            elbowZ = float.Lerp(zFront, zBack, t);
            elbowX = xSign * 0.28f;
            elbowY = 0.072f;
            handZ = elbowZ - 0.23f;
            handX = xSign * 0.24f;
            handY = 0.062f;
            grounded = true;
        }
        else
        {
            float t = (p - 0.5f) * 2f;
            float s = Smooth01(t);
            float arc = MathF.Sin(t * MathF.PI);
            elbowZ = float.Lerp(zBack, zFront, s);
            elbowX = xSign * (0.28f + 0.04f * arc);
            elbowY = 0.072f + 0.055f * arc;
            handZ = elbowZ - 0.22f;
            handX = xSign * (0.24f + 0.04f * arc);
            handY = 0.062f + 0.065f * arc;
            grounded = false;
        }

        // Relaxed grounded supine arms resting comfortably on the floor beside ribs/hips (hands angled toward pelvis/ground).
        Vector3 restElbow = new(xSign * (isLeadSide ? 0.27f : 0.29f), 0.074f, zRest);
        Vector3 restHand = new(xSign * (isLeadSide ? 0.21f : 0.25f), 0.068f, zRest - 0.24f);
        Vector3 elbow = Vector3.Lerp(restElbow, new Vector3(elbowX, elbowY, elbowZ), stride);
        Vector3 hand = Vector3.Lerp(restHand, new Vector3(handX, handY, handZ), stride);
        Vector3 pole = Vector3.Normalize(new Vector3(xSign * 0.72f, -0.45f, 0.52f));

        return new CrawlLimbTargets(elbow, hand, pole, grounded || stride < 0.05f, grounded || stride < 0.05f);
    }

    private static CrawlLimbTargets EvaluateBackLeg(float side, Vector3 hip, float limbPhase, float stride, float leadSign = 1f)
    {
        float p = ParametricGaitModel.Wrap01(limbPhase);
        // Feet STAY at -Z (zero head<->feet swap!); heels plant on ground with knees bent upward (+Y)!
        float xSign = -side;
        bool isCockedLeg = (side * leadSign) > 0f;
        float footFarZ = hip.Z - 0.64f;
        float footNearZ = hip.Z - 0.38f;
        // Asymmetric relaxed supine idle: lead/cocked leg bends higher with foot planted closer (-0.46 m),
        // opposite leg relaxes lower and slightly splayed out (-0.68 m) — natural MGSV supine posture!
        float footRestZ = hip.Z - (isCockedLeg ? 0.46f : 0.68f);
        float footRestX = xSign * (isCockedLeg ? 0.16f : 0.23f);

        float footZ, footX, footY;
        bool grounded;

        if (p < 0.5f)
        {
            float t = p * 2f;
            footZ = float.Lerp(footNearZ, footFarZ, t);
            footX = xSign * 0.18f;
            footY = 0.072f;
            grounded = true;
        }
        else
        {
            float t = (p - 0.5f) * 2f;
            float s = Smooth01(t);
            float arc = MathF.Sin(t * MathF.PI);
            footZ = float.Lerp(footFarZ, footNearZ, s);
            footX = xSign * (0.18f + 0.025f * arc);
            footY = 0.072f + 0.080f * arc;
            grounded = false;
        }

        Vector3 restFoot = new(footRestX, 0.072f, footRestZ);
        Vector3 foot = Vector3.Lerp(restFoot, new Vector3(footX, footY, footZ), stride);
        float idleKneeY = isCockedLeg ? 0.38f : 0.21f;
        float kneeY = float.Lerp(idleKneeY, 0.39f, stride);
        Vector3 knee = new(xSign * (isCockedLeg ? 0.19f : 0.27f), kneeY, (hip.Z + foot.Z) * 0.52f);
        Vector3 pole = Vector3.Normalize(new Vector3(xSign * (isCockedLeg ? 0.20f : 0.48f), isCockedLeg ? 0.96f : 0.85f, -0.14f));

        return new CrawlLimbTargets(knee, foot, pole, false, grounded || stride < 0.05f);
    }

    private static ParametricCrawlSample LerpSample(in ParametricCrawlSample a, in ParametricCrawlSample b, float t)
    {
        static CrawlLimbTargets LerpLimb(in CrawlLimbTargets la, in CrawlLimbTargets lb, float u) => new(
            Vector3.Lerp(la.MidJoint, lb.MidJoint, u),
            Vector3.Lerp(la.EndEffector, lb.EndEffector, u),
            Vector3.Normalize(Vector3.Lerp(la.PoleHint, lb.PoleHint, u)),
            u < 0.5f ? la.MidGrounded : lb.MidGrounded,
            u < 0.5f ? la.EndGrounded : lb.EndGrounded);

        return new ParametricCrawlSample
        {
            HipHeight = float.Lerp(a.HipHeight, b.HipHeight, t) + 0.045f * MathF.Sin(t * MathF.PI),
            HipLateralX = float.Lerp(a.HipLateralX, b.HipLateralX, t),
            SpineRollRad = float.Lerp(a.SpineRollRad, b.SpineRollRad, t),
            TrunkPitchRad = float.Lerp(a.TrunkPitchRad, b.TrunkPitchRad, t),
            TrunkRollRad = float.Lerp(a.TrunkRollRad, b.TrunkRollRad, t),
            TrunkYawRad = float.Lerp(a.TrunkYawRad, b.TrunkYawRad, t),

            SpinePitchRad = float.Lerp(a.SpinePitchRad, b.SpinePitchRad, t),
            SpineLateralRad = float.Lerp(a.SpineLateralRad, b.SpineLateralRad, t),
            SpineYawRad = float.Lerp(a.SpineYawRad, b.SpineYawRad, t),
            ChestPitchRad = float.Lerp(a.ChestPitchRad, b.ChestPitchRad, t),
            ChestLateralRad = float.Lerp(a.ChestLateralRad, b.ChestLateralRad, t),
            NeckPitchRad = float.Lerp(a.NeckPitchRad, b.NeckPitchRad, t),

            LeftArm = LerpLimb(in a.LeftArm, in b.LeftArm, t),
            RightArm = LerpLimb(in a.RightArm, in b.RightArm, t),
            LeftLeg = LerpLimb(in a.LeftLeg, in b.LeftLeg, t),
            RightLeg = LerpLimb(in a.RightLeg, in b.RightLeg, t),

            DriveLeftLeg = a.DriveLeftLeg,
            DriveRightLeg = a.DriveRightLeg,
            UseEndIkForLegs = t >= 0.5f,
        };
    }
}

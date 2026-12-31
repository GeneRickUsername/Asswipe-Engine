using System.Numerics;

namespace Asswipe.Shared.Animation;

/// <summary>Primary air-move or fall-recovery mode evaluated by <see cref="ParametricAirModel"/>.</summary>
public enum AirMoveKind
{
    None,
    AirFlip,
    FreefallArch,
    ZeroGFloat,
    FallFlail,
    ImpactShield,
    UkemiBrace,
    PainWrithe,
}

/// <summary>Explicit 2-bone IK target for a limb in character space (or pelvis-local space before flip spin).</summary>
public struct ParametricAirLimbTarget
{
    public Vector3 EndTarget;
    public Vector3 PoleDir;
    public float EndPitchRad;
}

/// <summary>Full-body procedural pose sample for aerial flips, freefall, zero-G floating, and active-ragdoll fall recovery.</summary>
public struct ParametricAirSample
{
    public bool Active;
    public float BlendWeight;

    /// <summary>Pelvis shift in character space relative to nominal standing hip height.</summary>
    public Vector3 PelvisOffset;

    /// <summary>Whole-body orientation delta applied around the pelvis/CoM (includes full 360° flip spin or belly-arch pitch!).</summary>
    public Quaternion RootRotation;

    /// <summary>Spinal &amp; head articulations in pelvis-aligned (body-local) space, rotated automatically with <see cref="RootRotation"/>.</summary>
    public float SpinePitchRad, SpineYawRad, SpineRollRad;
    public float ChestPitchRad, ChestYawRad, ChestRollRad;
    public float NeckPitchRad, NeckYawRad, NeckRollRad;
    public float HeadPitchRad, HeadYawRad, HeadRollRad;

    /// <summary>Procedural hand finger curl (0 = open spread, 0.30 = relaxed zero-G float, 0.80 = tight shin-grab/guard fist).</summary>
    public float HandCurl;

    /// <summary>
    /// When true, <see cref="LeftArm"/>, <see cref="RightArm"/>, <see cref="LeftLeg"/>, <see cref="RightLeg"/> are expressed
    /// in pelvis-relative body frame (before applying <see cref="RootRotation"/>) so 360° aerial flips have zero gimbal/chord lag.
    /// </summary>
    public bool LimbsInBodyFrame;

    /// <summary>Optional limb masks (e.g. grounded pain writhe yields arms when wound-clutch owns them).</summary>
    public bool DriveArms;
    public bool DriveLegs;

    public ParametricAirLimbTarget LeftArm;
    public ParametricAirLimbTarget RightArm;
    public ParametricAirLimbTarget LeftLeg;
    public ParametricAirLimbTarget RightLeg;
}

/// <summary>Inputs for evaluating a 360° directional aerial flip (Front, Back, Left/Right Side, or Diagonal).</summary>
public struct ParametricAirFlipInput
{
    /// <summary>0..1 normalized flip phase.</summary>
    public float Phase;
    /// <summary>Flip heading in character space (rad): 0 = Front Flip, ±PI = Back Flip, +PI/2 = Left Side Flip, -PI/2 = Right Side Flip.</summary>
    public float HeadingRad;
    /// <summary>0 = normal flip, 1 = launched out of a ledge roll (enters tighter tuck earlier).</summary>
    public float FromRoll;
    public float HipY, HipX, ShoulderHalfWidth, ArmLength, LegLength;
}

/// <summary>Inputs for controlled high-speed freefall belly-arch &amp; ground-proximity pre-impact spotting.</summary>
public struct ParametricFreefallInput
{
    /// <summary>Downward fall speed along -up (m/s, positive while falling).</summary>
    public float FallSpeed;
    /// <summary>Distance to ground below feet (m; float.PositiveInfinity if high/no hit).</summary>
    public float GroundDistance;
    /// <summary>Elapsed airborne time (s) for aerodynamic wind-buffet oscillation.</summary>
    public float Time;
    public float HipY, HipX, ShoulderHalfWidth, ArmLength, LegLength;
}

/// <summary>Inputs for NASA-STD-3001 microgravity Neutral Body Posture (Zero-G Floating).</summary>
public struct ParametricZeroGInput
{
    /// <summary>Elapsed time (s) for slow weightless breathing/drift.</summary>
    public float Time;
    /// <summary>Linear velocity in character space (m/s) for subtle drift-reach &amp; trailing legs.</summary>
    public Vector3 LocalVelocity;
    /// <summary>Angular tumble spin in character space (rad/s) for angular-momentum counter-balance.</summary>
    public Vector3 LocalSpin;
    public float HipY, HipX, ShoulderHalfWidth, ArmLength, LegLength;
}

/// <summary>Inputs for zero-keyframe active-ragdoll fall recovery (replaces legacy Fall_Flail_A/B/C, Fall_ProtectHead, Fall_Brace).</summary>
public struct ParametricFallRecoveryInput
{
    public float Time;
    public float FlailWeight;
    public float ProtectHeadWeight;
    public float FaceShieldWeight;
    public float BraceWeight;
    public float WritheWeight;
    /// <summary>0 = arms completely free, 1 = arms owned by wound clutch (leaves arms untouched during writhe/guard).</summary>
    public float ArmClutchWeight;
    /// <summary>Character-space direction of fall/impact for directional Ukemi breakfall catch (+Z forward, -Z backward, ±X sideways).</summary>
    public Vector3 ImpactDirChar;
    public float HipY, HipX, ShoulderHalfWidth, ArmLength, LegLength;
}

/// <summary>
/// Research-grounded zero-keyframe procedural kinematics for Air Moves &amp; Air/Ground Recovery:
/// <list type="bullet">
/// <item><b>Directional Aerial Flips</b> (Yeadon 1993; Yeadon &amp; King 2002): conservation of angular momentum (<c>H = I * omega</c>)
/// across Set/Reach -&gt; Minimum-Inertia Tight Ball Tuck (peak angular velocity) -&gt; Spot-Ground Open-Out rotational braking,
/// supporting continuous 360° headings (Front Flip, Back Flip, Left/Right Side Flip).</item>
/// <item><b>High-Speed Freefall Stable Arch &amp; Pre-Impact Brace</b>: skydiving belly-to-earth aerodynamic arch maximizing drag &amp; pitch stability,
/// transitioning cleanly into ground-spotting landing brace as terrain approaches.</item>
/// <item><b>Zero-G Neutral Body Posture</b> (NASA-STD-3001 / MSIS): 52° hip flexion, 12° hip abduction, 47° knee flexion (133° interior),
/// 21° ankle plantarflexion (111° interior), 36° shoulder flexion / 39° abduction, 58° elbow flexion (122° interior), 24° neck flexion,
/// with dynamic spin counter-balance and drift reach.</item>
/// <item><b>Zero-Keyframe Fall Recovery &amp; Ukemi</b>: tumbling flail, defensive skull/face shield, flexed-elbow impact brace / Judo Ukemi
/// directional breakfall slap-out, and grounded pain writhe.</item>
/// </list>
/// </summary>
public static class ParametricAirModel
{
    private const float Deg = MathF.PI / 180f;

    // =========================================================================================================
    // 1. DIRECTIONAL AERIAL FLIPS (Yeadon / King: Set -> Tight Ball Tuck -> Spot-Ground Open-Out)
    // =========================================================================================================

    /// <summary>
    /// Computes the non-uniform conservation-of-angular-momentum spin angle (0..2*PI) for a flip phase <paramref name="u"/>:
    /// slower during Set (0..0.18) and Open-Out braking (0.76..1.00), fastest during minimum-inertia Tight Tuck (0.22..0.72)!
    /// </summary>
    public static float EvaluateFlipSpinAngleRad(float u, float fromRoll = 0f)
    {
        u = Math.Clamp(u, 0f, 1f);
        // Integrate angular velocity omega(t) = H / I(t) analytically using a smooth bimodal inertia profile:
        // high I during Set & Open-Out, ~0.42x I during tight ball tuck -> smooth C2 S-curve peaking in mid-air!
        float setBias = float.Lerp(0.16f, 0.05f, Math.Clamp(fromRoll, 0f, 1f));
        float smooth = u * u * (3f - 2f * u);
        float quint = u * u * u * (u * (u * 6f - 15f) + 10f);
        // Blend slightly toward quintic so mid-tuck angular speed is ~1.85x faster than set/open-out!
        float progress = float.Lerp(smooth, quint, 0.62f - setBias);
        return progress * MathF.Tau;
    }

    public static ParametricAirSample EvaluateAirFlip(in ParametricAirFlipInput input)
    {
        float u = Math.Clamp(input.Phase, 0f, 1f);
        float hipY = input.HipY > 0.45f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.10f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float armLen = input.ArmLength > 0.25f ? input.ArmLength : 0.58f;
        float legLen = input.LegLength > 0.35f ? input.LegLength : 0.86f;

        // Classify heading smoothly across 360°: front (+1), back (-1), lateral (±1)
        float cosH = MathF.Cos(input.HeadingRad);
        float sinH = MathF.Sin(input.HeadingRad);
        float frontW = MathF.Max(0f, cosH);
        float backW = MathF.Max(0f, -cosH);
        float sideW = MathF.Abs(sinH);
        float sideSign = sinH >= 0f ? 1f : -1f; // +1 = Left Side Flip, -1 = Right Side Flip

        // Spin axis in character space: Cross(UnitY, flipDir) rotates head (+Y) directly into flipDir!
        Vector3 flipDir = new(sinH, 0f, cosH);
        Vector3 spinAxis = Vector3.Cross(Vector3.UnitY, flipDir);
        if (spinAxis.LengthSquared() < 1e-6f) spinAxis = Vector3.UnitX;
        spinAxis = Vector3.Normalize(spinAxis);

        float spinAngle = EvaluateFlipSpinAngleRad(u, input.FromRoll);
        Quaternion spinRot = Quaternion.CreateFromAxisAngle(spinAxis, spinAngle);

        // Phase envelopes (Set -> Tight Ball Tuck -> Spot-Ground Open-Out)
        float setW = Pulse(u, 0.00f, 0.10f, 0.24f) * (1f - 0.7f * Math.Clamp(input.FromRoll, 0f, 1f));
        float tuckW = Envelope(u, 0.12f, 0.28f, 0.68f, 0.84f);
        float openW = Pulse(u, 0.72f, 0.88f, 1.02f);

        // Spine & head articulation in pelvis-local frame:
        // - Front Flip: deep forward whip & chin tuck (+24° spine, +20° chest, +22° neck) -> straightens on open-out spotting floor!
        // - Back Flip: explosive arched Set (-14° spine/chest, head spotting horizon) -> tight knees-to-chest tuck -> open-out!
        // - Side Flip: lateral compact curl + forward knee tuck!
        float spinePitch = ((14f * frontW - 14f * backW + 6f * sideW) * setW + 26f * tuckW + 6f * openW) * Deg;
        float chestPitch = ((12f * frontW - 14f * backW + 4f * sideW) * setW + 22f * tuckW + 4f * openW) * Deg;
        float spineRoll = -sideSign * 14f * sideW * tuckW * Deg;
        float neckPitch = ((16f * frontW - 12f * backW) * setW + (22f * (1f - 0.55f * backW)) * tuckW + 14f * openW) * Deg;
        float headPitch = ((10f * frontW - 8f * backW) * setW + (16f * (1f - 0.60f * backW)) * tuckW + 10f * openW) * Deg;

        // Nominal pelvis-local shoulder & hip anchors (hip is at (0, 0, 0) in pelvis-local space!)
        float torsoH = hipY * 0.52f;
        Vector3 shL = new(+shW, torsoH, 0.04f);
        Vector3 shR = new(-shW, torsoH, 0.04f);
        Vector3 hpL = new(+hipX, -0.02f, 0f);
        Vector3 hpR = new(-hipX, -0.02f, 0f);

        // --- LEGS (pelvis-local: hip = 0) ---
        // Set: slightly bent push-off ready (backflip tall, frontflip gathering)
        Vector3 setFootL = hpL + new Vector3(+0.02f, -0.82f * legLen, -0.10f * legLen * frontW + 0.08f * legLen * backW);
        Vector3 setFootR = hpR + new Vector3(-0.02f, -0.82f * legLen, -0.10f * legLen * frontW + 0.08f * legLen * backW);

        // Tight Ball Tuck (Reference ref_somersault.jpg Frames 4-6!):
        // Knees driven high into chest (+Y/+Z), heels tucked tightly under glutes!
        Vector3 tuckFootL = hpL + new Vector3(+0.04f, -0.18f * legLen, +0.08f * legLen);
        Vector3 tuckFootR = hpR + new Vector3(-0.04f, -0.18f * legLen, +0.08f * legLen);

        // Open-Out Landing Kick (Reference ref_somersault.jpg Frames 7-8!):
        // Legs kick down & forward to brake rotation (I jumps up!) and meet the ground cleanly!
        Vector3 openFootL = hpL + new Vector3(+0.05f, -0.84f * legLen, +0.18f * legLen);
        Vector3 openFootR = hpR + new Vector3(-0.05f, -0.84f * legLen, +0.14f * legLen);

        Vector3 footL = Blend3(setFootL, tuckFootL, openFootL, setW, tuckW, openW);
        Vector3 footR = Blend3(setFootR, tuckFootR, openFootR, setW, tuckW, openW);

        // Knee poles drive strongly forward & UP toward chest during tuck!
        Vector3 lKneePole = Vector3.Normalize(new Vector3(+0.28f + 0.14f * tuckW, 0.72f * tuckW + 0.12f, 0.85f));
        Vector3 rKneePole = Vector3.Normalize(new Vector3(-0.28f - 0.14f * tuckW, 0.72f * tuckW + 0.12f, 0.85f));
        float anklePitch = (42f * tuckW + 24f * setW - 8f * openW) * Deg;

        // --- ARMS (pelvis-local) ---
        // Set: Front Flip whips arms forward-up then down; Back Flip throws arms explosively HIGH overhead!
        Vector3 setHandL = shL + new Vector3(
            +0.12f * armLen,
            (0.28f * frontW + 0.82f * backW + 0.45f * sideW) * armLen,
            (0.55f * frontW + 0.24f * backW + 0.25f * sideW) * armLen);
        Vector3 setHandR = new(-setHandL.X, setHandL.Y, setHandL.Z);

        // Tight Ball Tuck: both hands wrap right onto the tucked shins/knees!
        Vector3 tuckHandL = new(+hipX + 0.06f, 0.06f * legLen, +0.36f * legLen);
        Vector3 tuckHandR = new(-hipX - 0.06f, 0.06f * legLen, +0.36f * legLen);

        // Open-Out Rotational Brake (ref_somersault.jpg Frame 7-8): arms fling wide to increase I & arrest spin,
        // then settle forward-outward for athletic landing balance!
        float landPrepW = Smooth01((u - 0.84f) / 0.16f);
        Vector3 openHandL = shL + new Vector3(
            float.Lerp(+0.82f, +0.44f, landPrepW) * armLen,
            float.Lerp(+0.06f, -0.24f, landPrepW) * armLen,
            float.Lerp(-0.08f, +0.36f, landPrepW) * armLen);
        Vector3 openHandR = shR + new Vector3(
            -float.Lerp(+0.82f, +0.44f, landPrepW) * armLen,
            float.Lerp(+0.06f, -0.24f, landPrepW) * armLen,
            float.Lerp(-0.08f, +0.36f, landPrepW) * armLen);

        Vector3 handL = Blend3(setHandL, tuckHandL, openHandL, setW, tuckW, openW);
        Vector3 handR = Blend3(setHandR, tuckHandR, openHandR, setW, tuckW, openW);

        Vector3 lArmPole = Vector3.Normalize(new Vector3(+0.82f, -0.35f, -0.32f));
        Vector3 rArmPole = Vector3.Normalize(new Vector3(-0.82f, -0.35f, -0.32f));

        // Slight visual CoM lift during peak tuck so tucked body spins smoothly about its true CoM
        Vector3 pelvisOff = new(0f, 0.08f * tuckW, 0f);

        return new ParametricAirSample
        {
            Active = true,
            BlendWeight = 1f,
            PelvisOffset = pelvisOff,
            RootRotation = spinRot,
            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            SpineRollRad = spineRoll,
            NeckPitchRad = neckPitch,
            HeadPitchRad = headPitch,
            HandCurl = float.Lerp(0.35f, 0.82f, tuckW),
            LimbsInBodyFrame = true,
            DriveArms = true,
            DriveLegs = true,
            LeftArm = new ParametricAirLimbTarget { EndTarget = handL, PoleDir = lArmPole },
            RightArm = new ParametricAirLimbTarget { EndTarget = handR, PoleDir = rArmPole },
            LeftLeg = new ParametricAirLimbTarget { EndTarget = footL, PoleDir = lKneePole, EndPitchRad = anklePitch },
            RightLeg = new ParametricAirLimbTarget { EndTarget = footR, PoleDir = rKneePole, EndPitchRad = anklePitch },
        };
    }

    // =========================================================================================================
    // 2. HIGH-SPEED FREEFALL AERODYNAMIC BELLY-ARCH & GROUND-PROXIMITY PRE-IMPACT BRACE
    // =========================================================================================================

    public static ParametricAirSample EvaluateFreefall(in ParametricFreefallInput input)
    {
        float fallSpd = MathF.Max(0f, input.FallSpeed);
        // Activates smoothly above 6.5 m/s downward velocity (high drop / skydiving)
        float freefallW = Smooth01((fallSpd - 6.5f) / 5.5f);
        if (freefallW <= 1e-4f) return default;

        float hipY = input.HipY > 0.45f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.10f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float armLen = input.ArmLength > 0.25f ? input.ArmLength : 0.58f;
        float legLen = input.LegLength > 0.35f ? input.LegLength : 0.86f;

        // Ground proximity override: when ground is within 4.0 m, pull out of belly-arch into feet-first pre-impact spot & brace!
        float braceW = float.IsFinite(input.GroundDistance)
            ? Smooth01((4.2f - input.GroundDistance) / 2.6f)
            : 0f;
        float archW = freefallW * (1f - braceW);

        // Aerodynamic wind-buffet flutter (proportional to dynamic pressure v^2!)
        float buffet = Math.Clamp((fallSpd - 7f) / 14f, 0f, 1f);
        float flutterL = MathF.Sin(input.Time * 8.4f) * 0.045f * buffet;
        float flutterR = MathF.Sin(input.Time * 9.1f + 1.7f) * 0.045f * buffet;

        // Belly-Arch: pitches trunk forward ~+78° (belly facing -Y down toward earth) with dorsal banana arch!
        // Pre-Impact Brace: rotates back to ~+22° upright athletic landing prep!
        float trunkPitch = float.Lerp(22f * Deg, 78f * Deg, archW);
        Quaternion rootRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, trunkPitch);

        // Dorsal aerodynamic arch (-X extension in body frame) during freefall; forward flexion (+X) during pre-impact brace!
        float spinePitch = float.Lerp(+14f * Deg, -16f * Deg, archW);
        float chestPitch = float.Lerp(+10f * Deg, -18f * Deg, archW);
        float neckPitch = float.Lerp(+14f * Deg, -18f * Deg, archW); // Arch looks forward-down; Brace spots floor under feet!
        float headPitch = float.Lerp(+8f * Deg, -12f * Deg, archW);

        float torsoH = hipY * 0.52f;
        Vector3 shL = new(+shW, torsoH, 0.04f);
        Vector3 shR = new(-shW, torsoH, 0.04f);
        Vector3 hpL = new(+hipX, -0.02f, 0f);
        Vector3 hpR = new(-hipX, -0.02f, 0f);

        // Skydiving Boxman Arms (in body frame: +Y = toward head, +Z = belly-side, -Z = back-side!):
        // In belly-arch (+78° pitch), -Z points UPWARD into the sky! Wide-bent boxman elbows & hands raised toward -Z catch the wind!
        Vector3 archHandL = shL + new Vector3(+0.66f * armLen, +0.42f * armLen + flutterL, -0.38f * armLen + flutterL);
        Vector3 archHandR = shR + new Vector3(-0.66f * armLen, +0.42f * armLen + flutterR, -0.38f * armLen + flutterR);
        Vector3 braceHandL = shL + new Vector3(+0.42f * armLen, -0.12f * armLen, +0.58f * armLen);
        Vector3 braceHandR = shR + new Vector3(-0.42f * armLen, -0.12f * armLen, +0.58f * armLen);

        // Skydiving Arch Legs: thighs angled slightly back (-Z = skyward), knees flexed ~52° keeping feet high behind for stability!
        Vector3 archFootL = hpL + new Vector3(+0.26f * legLen, -0.66f * legLen, -0.48f * legLen + flutterR);
        Vector3 archFootR = hpR + new Vector3(-0.26f * legLen, -0.66f * legLen, -0.48f * legLen + flutterL);
        // Pre-Impact Brace Legs: knees bent forward-down ready to absorb impact / initiate auto-roll!
        Vector3 braceFootL = hpL + new Vector3(+0.08f * legLen, -0.74f * legLen, +0.28f * legLen);
        Vector3 braceFootR = hpR + new Vector3(-0.08f * legLen, -0.74f * legLen, +0.22f * legLen);

        Vector3 lArmPole = Vector3.Normalize(Vector3.Lerp(new Vector3(+0.80f, -0.35f, -0.48f), new Vector3(+0.84f, -0.05f, -0.54f), archW));
        Vector3 rArmPole = new(-lArmPole.X, lArmPole.Y, lArmPole.Z);
        Vector3 lLegPole = Vector3.Normalize(Vector3.Lerp(new Vector3(+0.18f, 0.15f, +0.96f), new Vector3(+0.35f, -0.25f, +0.90f), archW));
        Vector3 rLegPole = new(-lLegPole.X, lLegPole.Y, lLegPole.Z);

        return new ParametricAirSample
        {
            Active = true,
            BlendWeight = freefallW,
            PelvisOffset = Vector3.Zero,
            RootRotation = rootRot,
            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            NeckPitchRad = neckPitch,
            HeadPitchRad = headPitch,
            HandCurl = float.Lerp(0.35f, 0.18f, archW), // Open spread aerodynamic palms in skydiving arch!
            LimbsInBodyFrame = true,
            DriveArms = true,
            DriveLegs = true,
            LeftArm = new ParametricAirLimbTarget { EndTarget = Vector3.Lerp(braceHandL, archHandL, archW), PoleDir = lArmPole },
            RightArm = new ParametricAirLimbTarget { EndTarget = Vector3.Lerp(braceHandR, archHandR, archW), PoleDir = rArmPole },
            LeftLeg = new ParametricAirLimbTarget { EndTarget = Vector3.Lerp(braceFootL, archFootL, archW), PoleDir = lLegPole, EndPitchRad = float.Lerp(14f, 48f, archW) * Deg },
            RightLeg = new ParametricAirLimbTarget { EndTarget = Vector3.Lerp(braceFootR, archFootR, archW), PoleDir = rLegPole, EndPitchRad = float.Lerp(14f, 48f, archW) * Deg },
        };
    }

    // =========================================================================================================
    // 3. ZERO-G / MICROGRAVITY FLOATING (NASA-STD-3001 Neutral Body Posture + Spin Counter-Balance + Reach)
    // =========================================================================================================

    public static ParametricAirSample EvaluateZeroG(in ParametricZeroGInput input)
    {
        float hipY = input.HipY > 0.45f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.10f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float armLen = input.ArmLength > 0.25f ? input.ArmLength : 0.58f;
        float legLen = input.LegLength > 0.35f ? input.LegLength : 0.86f;

        // Slow weightless breathing & micro-drift (asynchronous left/right for organic zero-G suspension)
        float b1 = MathF.Sin(input.Time * 1.35f);
        float b2 = MathF.Sin(input.Time * 1.12f + 1.4f);
        float b3 = MathF.Cos(input.Time * 0.92f + 0.6f);

        // Spin counter-balance: when tumbling, widen arms & counter-twist slightly to increase moment of inertia!
        float spinMag = input.LocalSpin.Length();
        float spinW = Smooth01((spinMag - 0.30f) / 2.2f);
        float yawSpin = Math.Clamp(input.LocalSpin.Y, -3f, 3f);

        // Drift velocity reaction: when gliding forward/toward a station, arms reach gently ahead & legs trail slightly!
        float velMag = input.LocalVelocity.Length();
        float driftW = Smooth01((velMag - 0.6f) / 2.2f);
        Vector3 velDir = velMag > 0.1f ? input.LocalVelocity / velMag : Vector3.UnitZ;

        // NASA-STD-3001 Neutral Body Posture (ref_nbp.png):
        // - Gentle lumbar/thoracic forward curve, 15 deg microgravity line-of-sight neck/head tilt (24 deg cervical vertical ref)
        float trunkPitch = (4f + 2f * b1) * Deg;
        float spinePitch = (6f + 1.5f * b1) * Deg;
        float chestPitch = (4f + 1.5f * b2) * Deg;
        float neckPitch = (11f + 1.5f * b3) * Deg;
        float headPitch = (7f - 1.5f * b1) * Deg; // ~18 deg total gaze tilt (~15 deg microgravity line-of-sight!)

        float torsoH = hipY * 0.52f;
        Vector3 shL = new(+shW, torsoH, 0.04f);
        Vector3 shR = new(-shW, torsoH, 0.04f);
        Vector3 hpL = new(+hipX, -0.02f, 0f);
        Vector3 hpR = new(-hipX, -0.02f, 0f);

        // NASA NBP Legs:
        // Hip flexed ~54° forward (126° torso-thigh), abducted ~12° outward; Knee flexed ~54° (126-133° interior -> shins hang slightly back/vertical!);
        // Ankle plantarflexed ~21° (111° interior angle)!
        float l1 = legLen * 0.52f;
        float l2 = legLen * 0.48f;
        float hipFlex = (54f - 18f * driftW) * Deg;
        float hipAbd = (12f + 10f * spinW) * Deg;
        float shinFromVert = (-6f - 20f * driftW) * Deg; // Gentle semi-seated S-curve matching NASA Side View!

        Vector3 nbpFootOff(float sideSign, float driftPhase)
        {
            float thighX = sideSign * l1 * MathF.Sin(hipAbd);
            float thighY = -l1 * MathF.Cos(hipFlex) * MathF.Cos(hipAbd);
            float thighZ = +l1 * MathF.Sin(hipFlex);
            float shinY = -l2 * MathF.Cos(shinFromVert);
            float shinZ = +l2 * MathF.Sin(shinFromVert);
            return new Vector3(
                thighX + sideSign * 0.02f * b2,
                thighY + shinY + 0.03f * driftPhase,
                thighZ + shinZ + 0.03f * b3);
        }

        Vector3 footL = hpL + nbpFootOff(+1f, b1);
        Vector3 footR = hpR + nbpFootOff(-1f, -b2);
        Vector3 lKneePole = Vector3.Normalize(new Vector3(+0.24f + 0.12f * spinW, 0.25f, 0.94f));
        Vector3 rKneePole = Vector3.Normalize(new Vector3(-0.24f - 0.12f * spinW, 0.25f, 0.94f));

        // NASA NBP Arms:
        // Shoulder flexed ~36° forward & abducted ~39°; Elbow flexed ~62° (118-122° interior angle!) so forearms float
        // HORIZONTALLY at lower-chest / solar-plexus height, curving gently inward (matching NASA Side, Front, & Top diagrams!)
        float a1 = armLen * 0.52f;
        float a2 = armLen * 0.48f;
        float shFlex = 36f * Deg;
        float shAbd = (39f + 28f * spinW) * Deg;
        Vector3 nbpHandOff(float sideSign, float driftPhase)
        {
            float uX = sideSign * a1 * MathF.Sin(shAbd);
            float uY = -a1 * MathF.Cos(shFlex) * MathF.Cos(shAbd);
            float uZ = +a1 * MathF.Sin(shFlex);
            // Horizontal forearm floating forward (+Z) & curving slightly inward (-sideSign * X) at waist/chest height!
            float fX = sideSign * (-0.34f + 0.78f * spinW) * a2;
            float fY = (+0.26f + 0.08f * driftPhase) * a2;
            float fZ = (+0.86f - 0.25f * spinW) * a2;
            Vector3 hand = new(uX + fX, uY + fY, uZ + fZ);
            if (driftW > 0.01f)
                hand += velDir * (0.16f * armLen * driftW);
            return hand;
        }

        Vector3 handL = shL + nbpHandOff(+1f, b2);
        Vector3 handR = shR + nbpHandOff(-1f, b3);
        Vector3 lArmPole = Vector3.Normalize(new Vector3(+0.72f, -0.58f, -0.38f));
        Vector3 rArmPole = Vector3.Normalize(new Vector3(-0.72f, -0.58f, -0.38f));

        return new ParametricAirSample
        {
            Active = true,
            BlendWeight = 1f,
            PelvisOffset = new Vector3(0f, 0.03f * b1, 0f),
            RootRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, trunkPitch),
            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            ChestYawRad = -yawSpin * 8f * Deg * spinW,
            NeckPitchRad = neckPitch,
            HeadPitchRad = headPitch,
            HandCurl = 0.30f, // Soft relaxed floating fingers!
            LimbsInBodyFrame = true,
            DriveArms = true,
            DriveLegs = true,
            LeftArm = new ParametricAirLimbTarget { EndTarget = handL, PoleDir = lArmPole },
            RightArm = new ParametricAirLimbTarget { EndTarget = handR, PoleDir = rArmPole },
            LeftLeg = new ParametricAirLimbTarget { EndTarget = footL, PoleDir = lKneePole, EndPitchRad = 21f * Deg }, // NASA 111° ankle!
            RightLeg = new ParametricAirLimbTarget { EndTarget = footR, PoleDir = rKneePole, EndPitchRad = 21f * Deg },
        };
    }

    // =========================================================================================================
    // 4. ACTIVE-RAGDOLL FALL RECOVERY & UKEMI (Zero-Keyframe Flail, Head/Face Shield, Ukemi Brace, Pain Writhe)
    // =========================================================================================================

    public static ParametricAirSample EvaluateFallRecovery(in ParametricFallRecoveryInput input)
    {
        float flailW = Math.Clamp(input.FlailWeight, 0f, 1f);
        float protectW = Math.Clamp(input.ProtectHeadWeight, 0f, 1f);
        float faceW = Math.Clamp(input.FaceShieldWeight, 0f, 1f);
        float braceW = Math.Clamp(input.BraceWeight, 0f, 1f);
        float writheW = Math.Clamp(input.WritheWeight, 0f, 1f);
        float total = flailW + protectW + faceW + braceW + writheW;
        if (total <= 1e-4f) return default;

        float hipY = input.HipY > 0.45f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.10f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float armLen = input.ArmLength > 0.25f ? input.ArmLength : 0.58f;
        float legLen = input.LegLength > 0.35f ? input.LegLength : 0.86f;

        float torsoH = hipY * 0.52f;
        Vector3 shL = new(+shW, torsoH, 0.04f);
        Vector3 shR = new(-shW, torsoH, 0.04f);
        Vector3 hpL = new(+hipX, -0.02f, 0f);
        Vector3 hpR = new(-hipX, -0.02f, 0f);

        float t = input.Time;

        // Normalize blend weights across active reactions
        float inv = 1f / total;
        float wFlail = flailW * inv;
        float wShield = (protectW + faceW) * inv;
        float wBrace = braceW * inv;
        float wWrithe = writheW * inv;

        // --- A. Tumbling Air Flail (asymmetric high-speed windmilling arms & bicycling panicked legs) ---
        float aL = t * 7.8f, aR = t * 7.4f + 2.75f;
        Vector3 flailHandL = shL + new Vector3((+0.42f + 0.30f * MathF.Cos(aL)) * armLen, (0.28f + 0.52f * MathF.Sin(aL)) * armLen, (0.24f + 0.36f * MathF.Cos(aL)) * armLen);
        Vector3 flailHandR = shR + new Vector3((-0.42f - 0.30f * MathF.Cos(aR)) * armLen, (0.28f + 0.52f * MathF.Sin(aR)) * armLen, (0.24f + 0.36f * MathF.Cos(aR)) * armLen);
        Vector3 flailFootL = hpL + new Vector3(+0.14f * legLen, (-0.56f + 0.28f * MathF.Sin(aL * 0.85f)) * legLen, (0.14f + 0.34f * MathF.Cos(aL * 0.85f)) * legLen);
        Vector3 flailFootR = hpR + new Vector3(-0.14f * legLen, (-0.56f + 0.28f * MathF.Sin(aR * 0.85f)) * legLen, (0.14f + 0.34f * MathF.Cos(aR * 0.85f)) * legLen);

        // --- B. Head / Face Impact Shield (chin tucked hard, forearms crossed over brow/face, knees drawn up defensively!) ---
        Vector3 shieldHandL = shL + new Vector3(-0.16f * armLen, +0.34f * armLen, +0.26f * armLen); // Crosses over forehead/face
        Vector3 shieldHandR = shR + new Vector3(+0.16f * armLen, +0.28f * armLen, +0.30f * armLen);
        Vector3 shieldFootL = hpL + new Vector3(+0.06f * legLen, -0.34f * legLen, +0.24f * legLen); // Fetal defensive tuck
        Vector3 shieldFootR = hpR + new Vector3(-0.06f * legLen, -0.36f * legLen, +0.20f * legLen);

        // --- C. Directional Ukemi / Shock-Absorbing Impact Brace (flexed elbows, NEVER locked FOOSH arms!) ---
        Vector3 dir = input.ImpactDirChar;
        float dLen = new Vector2(dir.X, dir.Z).Length();
        float fwd = dLen > 0.05f ? dir.Z / dLen : 1f;
        float left = dLen > 0.05f ? dir.X / dLen : 0f;
        float back = MathF.Max(0f, -fwd);
        float front = MathF.Max(0f, fwd);

        // Forward brace: both hands forward-down with ~30° shock-absorbing elbow flex;
        // Backward Ukemi: chin tucked hard, arms slapped 40° out-down-back protecting spine/head;
        // Lateral Yoko Ukemi: near arm slapped out-down at 38° angle!
        Vector3 braceHandL = shL + new Vector3(
            (+0.22f * front + 0.60f * back + 0.55f * MathF.Max(0f, left)) * armLen,
            (+0.06f * front - 0.58f * back - 0.35f * MathF.Max(0f, left)) * armLen,
            (+0.78f * front - 0.24f * back) * armLen);
        Vector3 braceHandR = shR + new Vector3(
            (-0.22f * front - 0.60f * back - 0.55f * MathF.Max(0f, -left)) * armLen,
            (+0.06f * front - 0.58f * back - 0.35f * MathF.Max(0f, -left)) * armLen,
            (+0.78f * front - 0.24f * back) * armLen);
        Vector3 braceFootL = hpL + new Vector3(+0.10f * legLen, -0.68f * legLen, (+0.26f * front + 0.38f * back) * legLen);
        Vector3 braceFootR = hpR + new Vector3(-0.10f * legLen, -0.68f * legLen, (+0.20f * front + 0.32f * back) * legLen);

        // --- D. Grounded Pain Writhe (uneven kicking legs, curled torso, thrashing free arms) ---
        float kL = MathF.Sin(t * 9.5f);
        float kR = MathF.Sin(t * 8.3f + 2.1f);
        Vector3 writheHandL = shL + new Vector3(+0.10f * armLen, (-0.18f + 0.22f * MathF.Sin(t * 3.1f)) * armLen, (+0.34f + 0.14f * MathF.Cos(t * 2.7f)) * armLen);
        Vector3 writheHandR = shR + new Vector3(-0.10f * armLen, (-0.18f + 0.22f * MathF.Sin(t * 2.6f + 1.8f)) * armLen, (+0.34f + 0.14f * MathF.Cos(t * 2.3f + 1.2f)) * armLen);
        Vector3 writheFootL = hpL + new Vector3(+0.12f * legLen, (-0.54f + 0.26f * kL) * legLen, (0.28f + 0.24f * MathF.Max(0f, kL)) * legLen);
        Vector3 writheFootR = hpR + new Vector3(-0.12f * legLen, (-0.54f + 0.26f * kR) * legLen, (0.28f + 0.24f * MathF.Max(0f, kR)) * legLen);

        // Blend across active recovery states
        Vector3 handL = flailHandL * wFlail + shieldHandL * wShield + braceHandL * wBrace + writheHandL * wWrithe;
        Vector3 handR = flailHandR * wFlail + shieldHandR * wShield + braceHandR * wBrace + writheHandR * wWrithe;
        Vector3 footL = flailFootL * wFlail + shieldFootL * wShield + braceFootL * wBrace + writheFootL * wWrithe;
        Vector3 footR = flailFootR * wFlail + shieldFootR * wShield + braceFootR * wBrace + writheFootR * wWrithe;

        // Spine & Head protection (tuck chin hard in shield, backward ukemi, and writhe!)
        float spinePitch = (6f * MathF.Sin(t * 4.5f) * wFlail + 20f * wShield + (14f * back + 6f * front) * wBrace + (14f + 8f * MathF.Sin(t * 2.0f)) * wWrithe) * Deg;
        float chestPitch = (16f * wShield + 10f * back * wBrace + 10f * wWrithe) * Deg;
        float chestYaw = (16f * MathF.Sin(t * 5.2f) * wFlail + 22f * MathF.Sin(t * 1.6f) * wWrithe) * Deg;
        float neckPitch = (-6f * wFlail + 22f * wShield + (24f * back - 8f * front) * wBrace + 12f * wWrithe) * Deg;
        float headPitch = (-4f * wFlail + 18f * wShield + (18f * back - 6f * front) * wBrace + 10f * wWrithe) * Deg;

        // Elbow poles pull tight in front of ribs/chest when shielding head, wide-down when bracing/flailing
        Vector3 lArmPole = Vector3.Normalize(new Vector3(+0.55f + 0.30f * (wFlail + wBrace), -0.55f, +0.35f * wShield - 0.45f * (wFlail + wBrace)));
        Vector3 rArmPole = new(-lArmPole.X, lArmPole.Y, lArmPole.Z);
        Vector3 lLegPole = Vector3.Normalize(new Vector3(+0.28f, 0.35f * (wShield + wWrithe) + 0.15f, 0.90f));
        Vector3 rLegPole = new(-lLegPole.X, lLegPole.Y, lLegPole.Z);

        float blendWeight = Math.Clamp(total, 0f, 1f);
        return new ParametricAirSample
        {
            Active = true,
            BlendWeight = blendWeight,
            PelvisOffset = Vector3.Zero,
            RootRotation = Quaternion.Identity,
            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            ChestYawRad = chestYaw,
            NeckPitchRad = neckPitch,
            HeadPitchRad = headPitch,
            HandCurl = float.Lerp(0.15f, 0.72f, wShield + 0.6f * wWrithe), // Open slap palms for Ukemi Brace; clenched shield fists for Head Shield!
            LimbsInBodyFrame = true,
            DriveArms = input.ArmClutchWeight < 0.85f,
            DriveLegs = true,
            LeftArm = new ParametricAirLimbTarget { EndTarget = handL, PoleDir = lArmPole },
            RightArm = new ParametricAirLimbTarget { EndTarget = handR, PoleDir = rArmPole },
            LeftLeg = new ParametricAirLimbTarget { EndTarget = footL, PoleDir = lLegPole, EndPitchRad = (24f * wFlail + 12f * wShield) * Deg },
            RightLeg = new ParametricAirLimbTarget { EndTarget = footR, PoleDir = rLegPole, EndPitchRad = (24f * wFlail + 12f * wShield) * Deg },
        };
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static Vector3 Blend3(Vector3 a, Vector3 b, Vector3 c, float wa, float wb, float wc)
    {
        float sum = wa + wb + wc;
        if (sum <= 1e-5f) return a;
        return (a * wa + b * wb + c * wc) / sum;
    }

    private static float Pulse(float u, float start, float peak, float end)
    {
        if (u <= start || u >= end) return 0f;
        return u <= peak
            ? Smooth01((u - start) / MathF.Max(1e-4f, peak - start))
            : 1f - Smooth01((u - peak) / MathF.Max(1e-4f, end - peak));
    }

    private static float Envelope(float u, float riseStart, float riseEnd, float fallStart, float fallEnd)
    {
        if (u <= riseStart || u >= fallEnd) return 0f;
        if (u < riseEnd) return Smooth01((u - riseStart) / MathF.Max(1e-4f, riseEnd - riseStart));
        if (u <= fallStart) return 1f;
        return 1f - Smooth01((u - fallStart) / MathF.Max(1e-4f, fallEnd - fallStart));
    }

    private static float Smooth01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }
}

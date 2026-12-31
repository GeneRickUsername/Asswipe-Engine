using System.Numerics;
using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to <see cref="ParametricCombatModel"/> for evaluating guards, strikes, draws/stows, and clinch maneuvers.</summary>
public struct ParametricCombatInput
{
    public SwordSchool SwordStyle;
    public UnarmedSchool UnarmedStyle;
    public WeaponGripStyle GripStyle;
    public WeaponDrawStyle DrawStyle;
    public CombatGuardKind Guard;
    public CombatTechniqueKind Technique;
    /// <summary>0..1 normalized progress across <see cref="Technique"/> (0..0.34 windup, 0.34..0.68 active strike, 0.68..1.0 follow-through &amp; recovery).</summary>
    public float Phase;
    /// <summary>True when holding a melee weapon/sword; false when unarmed.</summary>
    public bool Armed;
    /// <summary>True when locked in a close-quarters clinch grapple.</summary>
    public bool InClinch;
    /// <summary>True when mirroring for a left-handed fighter.</summary>
    public bool Mirror;
    /// <summary>Distance (m) from primary grip socket to support hand socket along weapon +Z (-0.11m pommel, +0.22m half-sword choke grip).</summary>
    public float SupportSocketOffsetZ;
    /// <summary>Measured skeleton dimensions (m).</summary>
    public float HipY, HipX, FootY, ShoulderHalfWidth, ArmLength, LegLength;
}

/// <summary>Explicit character-space target for a combat arm or leg.</summary>
public struct ParametricCombatLimb
{
    public Vector3 EndTarget;
    public Vector3 PoleDir;
    public float AnklePitchRad;
}

/// <summary>
/// Full-body pure-procedural combat sample in character space (+X left, +Y up, +Z forward):
/// stance pelvis shift &amp; rotation, kinetic-chain thoracic twist, head gaze lock, 2-bone IK primary &amp; support arms,
/// explicit blade axis &amp; edge alignment (<see cref="BladeDir"/>, <see cref="EdgeNormal"/>), and planted/kicking feet!
/// </summary>
public struct ParametricCombatSample
{
    public bool Active;
    public Vector3 PelvisOffset;
    public float PelvisPitchRad, PelvisYawRad, PelvisRollRad;
    public float SpinePitchRad, SpineYawRad, SpineRollRad;
    public float ChestPitchRad, ChestYawRad, ChestRollRad;
    public float NeckPitchRad, NeckYawRad;
    public float HeadPitchRad, HeadYawRad;

    public bool DriveLegs;
    public bool LeftFootGrounded;
    public bool RightFootGrounded;
    public ParametricCombatLimb LeftLeg;
    public ParametricCombatLimb RightLeg;

    public ParametricCombatLimb LeftArm;
    public ParametricCombatLimb RightArm;

    /// <summary>True when the weapon orientation (<see cref="BladeDir"/>, <see cref="EdgeNormal"/>) drives the primary hand rotation.</summary>
    public bool HasBladeOrientation;
    /// <summary>Unit direction of the sword blade (+Z in weapon local space) in character space.</summary>
    public Vector3 BladeDir;
    /// <summary>Unit direction of the sword's true cutting edge (+Y in weapon local space) for authentic edge alignment (Schneid / Hasuji).</summary>
    public Vector3 EdgeNormal;
    /// <summary>True when the support hand locks onto the weapon's pommel/choke socket via <see cref="BladeDir"/>.</summary>
    public bool LockSupportToWeapon;
    /// <summary>Distance along <see cref="BladeDir"/> from primary grip to support hand (-0.11m pommel, +0.24m half-sword).</summary>
    public float SupportOffsetAlongBlade;

    public float LeftHandCurl;
    public float RightHandCurl;
}

/// <summary>
/// Research-grounded zero-keyframe procedural kinematics for Western &amp; Eastern Swordsmanship, Unarmed Striking,
/// Scabbard Draw/Stow (<c>WesternCrossDraw</c> &amp; <c>IaidoNukitsuke</c> / <c>Noto</c>), and Grappling/Clinching:
/// <list type="bullet">
/// <item><b>Western Longsword (Liechtenauer / Fiore)</b>: bladed 32-38 deg passing stance, Vom Tag / Ochs / Pflug / Alber / Half-Sword guards,
/// Zornhau / Unterhau / Mittelhau / Stich / PommelStrike with true edge alignment and two-handed lever fulcrum.</item>
/// <item><b>Eastern Kenjutsu &amp; Iaido</b>: squared upright suri-ashi stance, Chudan / Jodan / Hasso / Gedan / Waki kamae,
/// ShomenUchi / Kesagiri / GyakuKesa / Suihei / Tsuki, plus Iaido Nukitsuke (saya-biki scabbard pullback + draw-cut) &amp; reverse thumb-guided Noto.</item>
/// <item><b>Unarmed Combat (Boxing / Muay Thai / Judo / Ringen)</b>: ground-up kinetic-chain Jab / Cross / Hook / Uppercut,
/// Muay Thai Elbow / Clinch Knee / Teep / Shin Roundhouse (pivoted base, turned hip, counterbalance arm whip),
/// Collar-Tie &amp; Underhook Clinch, Judo O-Goshi Hip Throw (Kuzushi -&gt; deep hip-drop Tsukuri -&gt; Kake), and De-Ashi-Barai Foot Sweep.</item>
/// </list>
/// </summary>
public static class ParametricCombatModel
{
    private const float Deg = MathF.PI / 180f;

    public static ParametricCombatSample Evaluate(in ParametricCombatInput input)
    {
        float hipY = input.HipY > 0.45f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.10f;
        float footY = input.FootY > 0.02f ? input.FootY : 0.11f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float armLen = input.ArmLength > 0.25f ? input.ArmLength : 0.58f;
        float legLen = input.LegLength > 0.35f ? input.LegLength : 0.86f;

        // 1. Evaluate base guard posture (always serves as start & recovery anchor!)
        var guardSample = EvaluateGuard(input.Guard, input.GripStyle, input.Armed, hipY, hipX, footY, shW, armLen, legLen);

        ParametricCombatSample result;
        if (input.Technique == CombatTechniqueKind.None)
        {
            result = guardSample;
        }
        else if (input.Technique is CombatTechniqueKind.DrawWeapon or CombatTechniqueKind.StowWeapon or CombatTechniqueKind.Nukitsuke)
        {
            result = EvaluateDrawOrStow(in input, in guardSample, hipY, hipX, footY, shW, armLen, legLen);
        }
        else if (input.Technique is CombatTechniqueKind.CollarTieClinch or CombatTechniqueKind.UnderhookClinch
                 or CombatTechniqueKind.HipThrowOGoshi or CombatTechniqueKind.FootSweepDeAshi
                 or CombatTechniqueKind.ClinchShove or CombatTechniqueKind.WeaponStripDisarm)
        {
            result = EvaluateClinch(in input, hipY, hipX, footY, shW, armLen, legLen);
        }
        else if (input.Technique is CombatTechniqueKind.Jab or CombatTechniqueKind.Cross or CombatTechniqueKind.LeadHook
                 or CombatTechniqueKind.Uppercut or CombatTechniqueKind.ElbowSlash or CombatTechniqueKind.ClinchKnee
                 or CombatTechniqueKind.TeepPushKick or CombatTechniqueKind.RoundhouseKick)
        {
            result = EvaluateUnarmedStrike(in input, in guardSample, hipY, hipX, footY, shW, armLen, legLen);
        }
        else
        {
            result = EvaluateSwordStrike(in input, in guardSample, hipY, hipX, footY, shW, armLen, legLen);
        }

        // Enforce two-handed / half-sword support hand locking directly along the live blade vector!
        if (result.HasBladeOrientation && result.LockSupportToWeapon)
        {
            Vector3 bDir = NormalizeSafe(result.BladeDir, Vector3.UnitZ);
            Vector3 eNorm = NormalizeSafe(result.EdgeNormal, Vector3.UnitY);
            // Offset along blade (-0.11m pommel for TwoHanded; +0.24m mid-blade for HalfSword) + slight lateral hand clearance
            float off = input.GripStyle == WeaponGripStyle.HalfSword
                ? (input.SupportSocketOffsetZ > 0.05f ? input.SupportSocketOffsetZ : 0.24f)
                : (result.SupportOffsetAlongBlade != 0f ? result.SupportOffsetAlongBlade : -0.115f);
            result.LeftArm.EndTarget = result.RightArm.EndTarget + bDir * off;
            result.LeftArm.PoleDir = NormalizeSafe(new Vector3(+0.82f, -0.45f, -0.20f) - eNorm * 0.12f, Vector3.UnitX);
            result.LeftHandCurl = 0.88f;
        }

        if (input.Mirror)
            result = MirrorSample(in result);

        return result;
    }

    // =========================================================================================================
    // 1. GUARDS (Western Vier Leger + Half-Sword, Eastern Go-ho-no-kamae, Unarmed Boxing / Muay Thai / Wrestling)
    // =========================================================================================================

    private static ParametricCombatSample EvaluateGuard(
        CombatGuardKind guard, WeaponGripStyle grip, bool armed,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float sH = hipY / 0.96f;
        // Defaults (overridden cleanly per school/guard)
        float dropY = -0.10f * sH;
        float pelvPitch = 8f * Deg, pelvYaw = -24f * Deg;
        float spinePitch = 6f * Deg, chestPitch = 4f * Deg, chestYaw = 10f * Deg;
        float leftFootZ = +0.26f * sH, rightFootZ = -0.24f * sH, stanceX = hipX + 0.07f * sH;

        Vector3 rHand = new(-0.10f * sH, 1.18f * sH, 0.36f * sH);
        Vector3 lHand = new(+0.14f * sH, 1.16f * sH, 0.34f * sH);
        Vector3 rArmPole = NormalizeSafe(new(-0.78f, -0.52f, -0.34f), -Vector3.UnitX);
        Vector3 lArmPole = NormalizeSafe(new(+0.78f, -0.52f, -0.34f), Vector3.UnitX);
        Vector3 bladeDir = NormalizeSafe(new(0.05f, 0.55f, 0.83f), Vector3.UnitZ);
        Vector3 edgeNorm = NormalizeSafe(new(0.0f, 0.83f, -0.55f), Vector3.UnitY);
        bool hasBlade = armed;
        bool lockTwoHand = armed && grip is WeaponGripStyle.TwoHanded or WeaponGripStyle.HalfSword;
        float supOff = grip == WeaponGripStyle.HalfSword ? 0.24f : -0.115f;
        float lCurl = 0.82f, rCurl = 0.88f;

        switch (guard)
        {
            // --- WESTERN LONGSWORD (Liechtenauer / Fiore: low wide bladed passing stance, lever grip!) ---
            case CombatGuardKind.VomTag:
                // Hilt high by right shoulder/ear, blade angled back-up 48 deg ready for Zornhau!
                dropY = -0.13f * sH; pelvPitch = 10f * Deg; pelvYaw = -34f * Deg; chestYaw = 14f * Deg;
                leftFootZ = +0.34f * sH; rightFootZ = -0.30f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(-0.22f * sH, 1.54f * sH, 0.14f * sH);
                rArmPole = NormalizeSafe(new(-0.84f, -0.42f, +0.34f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(-0.08f, +0.76f, -0.64f), Vector3.UnitY);
                edgeNorm = NormalizeSafe(new(0.0f, +0.64f, +0.76f), Vector3.UnitZ);
                break;

            case CombatGuardKind.Ochs:
                // High hanging guard by right temple, point aimed forward-down at opponent's face!
                dropY = -0.14f * sH; pelvPitch = 11f * Deg; pelvYaw = -36f * Deg; chestYaw = 18f * Deg;
                leftFootZ = +0.34f * sH; rightFootZ = -0.28f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(-0.18f * sH, 1.58f * sH, 0.24f * sH);
                rArmPole = NormalizeSafe(new(-0.78f, -0.30f, +0.55f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(+0.20f, -0.24f, +0.95f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(+0.85f, +0.50f, -0.12f), Vector3.UnitX);
                break;

            case CombatGuardKind.Pflug:
                // Low-mid centerline guard (Talhoffer): hilt tucked by right hip/ribs, point threatening chest/throat!
                dropY = -0.15f * sH; pelvPitch = 12f * Deg; pelvYaw = -34f * Deg; chestYaw = 16f * Deg;
                leftFootZ = +0.36f * sH; rightFootZ = -0.30f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(-0.16f * sH, 1.00f * sH, 0.26f * sH);
                rArmPole = NormalizeSafe(new(-0.75f, -0.45f, -0.48f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(+0.16f, +0.44f, +0.88f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(-0.12f, +0.89f, -0.44f), Vector3.UnitY);
                break;

            case CombatGuardKind.Alber:
                // The Fool: wide low baiting guard, hilt centered low in front of pelvis, point angled down toward floor!
                dropY = -0.15f * sH; pelvPitch = 14f * Deg; pelvYaw = -26f * Deg; chestYaw = 12f * Deg;
                leftFootZ = +0.32f * sH; rightFootZ = -0.30f * sH; stanceX = hipX + 0.10f * sH;
                rHand = new(-0.04f * sH, 0.88f * sH, 0.34f * sH);
                bladeDir = NormalizeSafe(new(0.02f, -0.68f, +0.73f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(0.0f, +0.73f, +0.68f), Vector3.UnitY);
                break;

            case CombatGuardKind.HalfSwordGuard:
                // Armored Halbschwert: left hand chokes mid-blade (+0.26m) like a short spear for pinpoint thrusts & pommel leverage!
                dropY = -0.17f * sH; pelvPitch = 16f * Deg; pelvYaw = -42f * Deg; chestYaw = 22f * Deg;
                leftFootZ = +0.38f * sH; rightFootZ = -0.32f * sH; stanceX = hipX + 0.10f * sH;
                rHand = new(-0.16f * sH, 1.06f * sH, 0.18f * sH);
                bladeDir = NormalizeSafe(new(+0.22f, +0.20f, +0.95f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(0.0f, +0.98f, -0.20f), Vector3.UnitY);
                lockTwoHand = armed;
                supOff = 0.26f;
                break;

            // --- EASTERN KENJUTSU / KENDO (Squared upright suri-ashi stance, centered tanden core!) ---
            case CombatGuardKind.Chudan:
                // Squared upright hips, right foot forward, left heel poised, hands centered in front of navel, kissaki at eyes!
                dropY = -0.07f * sH; pelvPitch = 4f * Deg; pelvYaw = -8f * Deg; spinePitch = 3f * Deg; chestPitch = 2f * Deg; chestYaw = 4f * Deg;
                leftFootZ = -0.22f * sH; rightFootZ = +0.26f * sH; stanceX = hipX + 0.05f * sH;
                rHand = new(-0.02f * sH, 1.08f * sH, 0.36f * sH);
                rArmPole = NormalizeSafe(new(-0.74f, -0.58f, -0.34f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(0.0f, +0.46f, +0.89f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(0.0f, +0.89f, -0.46f), Vector3.UnitY);
                break;

            case CombatGuardKind.Jodan:
                // Hidari-Jodan: left foot forward, upright commanding spine, hands high above brow, blade angled 45 deg back!
                dropY = -0.08f * sH; pelvPitch = 3f * Deg; pelvYaw = -12f * Deg; spinePitch = -3f * Deg; chestPitch = -3f * Deg; chestYaw = 6f * Deg;
                leftFootZ = +0.30f * sH; rightFootZ = -0.26f * sH; stanceX = hipX + 0.07f * sH;
                rHand = new(-0.04f * sH, 1.82f * sH, 0.16f * sH);
                rArmPole = NormalizeSafe(new(-0.84f, -0.18f, +0.52f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(0.0f, +0.62f, -0.78f), Vector3.UnitY);
                edgeNorm = NormalizeSafe(new(0.0f, +0.78f, +0.62f), Vector3.UnitZ);
                break;

            case CombatGuardKind.Hasso:
                // Eight-Sided Guard (ref_kendo_hasso.jpg): left foot forward, hilt tucked beside right cheek/shoulder, blade nearly vertical!
                dropY = -0.07f * sH; pelvPitch = 4f * Deg; pelvYaw = -16f * Deg; spinePitch = 2f * Deg; chestPitch = 2f * Deg; chestYaw = 8f * Deg;
                leftFootZ = +0.26f * sH; rightFootZ = -0.24f * sH; stanceX = hipX + 0.06f * sH;
                rHand = new(-0.20f * sH, 1.44f * sH, 0.22f * sH);
                rArmPole = NormalizeSafe(new(-0.68f, -0.68f, +0.28f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(-0.04f, +0.95f, -0.30f), Vector3.UnitY);
                edgeNorm = NormalizeSafe(new(0.0f, +0.30f, +0.95f), Vector3.UnitZ);
                break;

            case CombatGuardKind.Gedan:
                // Low Kenjutsu guard: squared stance, hands low in front of waist, tip aimed at opponent's knees!
                dropY = -0.09f * sH; pelvPitch = 6f * Deg; pelvYaw = -8f * Deg; chestYaw = 4f * Deg;
                leftFootZ = -0.20f * sH; rightFootZ = +0.26f * sH; stanceX = hipX + 0.05f * sH;
                rHand = new(-0.02f * sH, 0.94f * sH, 0.34f * sH);
                bladeDir = NormalizeSafe(new(0.0f, -0.34f, +0.94f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(0.0f, +0.94f, +0.34f), Vector3.UnitY);
                break;

            case CombatGuardKind.Waki:
                // Hidden side stance: deeply bladed right-rear, sword concealed behind right thigh!
                dropY = -0.12f * sH; pelvPitch = 8f * Deg; pelvYaw = -42f * Deg; chestYaw = 12f * Deg;
                leftFootZ = +0.32f * sH; rightFootZ = -0.28f * sH; stanceX = hipX + 0.08f * sH;
                rHand = new(-0.28f * sH, 0.96f * sH, -0.08f * sH);
                bladeDir = NormalizeSafe(new(-0.22f, -0.26f, -0.94f), -Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(0.0f, +0.96f, -0.26f), Vector3.UnitY);
                break;

            // --- UNARMED GUARDS (Boxing High Guard, Muay Thai Long Guard, Judo/Ringen Wrestling Stance) ---
            case CombatGuardKind.BoxingHighGuard:
                dropY = -0.11f * sH; pelvPitch = 10f * Deg; pelvYaw = -32f * Deg; spinePitch = 8f * Deg; chestPitch = 8f * Deg; chestYaw = 14f * Deg;
                leftFootZ = +0.28f * sH; rightFootZ = -0.26f * sH; stanceX = hipX + 0.08f * sH;
                // Rear hand glued in front of right jaw/cheekbone; lead hand slightly further forward protecting brow/nose; elbows tight to ribs!
                rHand = new(-0.14f * sH, 1.44f * sH, 0.40f * sH);
                lHand = new(+0.12f * sH, 1.44f * sH, 0.54f * sH);
                rArmPole = NormalizeSafe(new(-0.42f, -0.84f, +0.34f), -Vector3.UnitY);
                lArmPole = NormalizeSafe(new(+0.42f, -0.84f, +0.34f), -Vector3.UnitY);
                hasBlade = false; lockTwoHand = false; lCurl = 0.94f; rCurl = 0.94f;
                break;

            case CombatGuardKind.MuayThaiLongGuard:
                dropY = -0.08f * sH; pelvPitch = 5f * Deg; pelvYaw = -16f * Deg; spinePitch = 4f * Deg; chestPitch = 4f * Deg; chestYaw = 8f * Deg;
                leftFootZ = +0.24f * sH; rightFootZ = -0.24f * sH; stanceX = hipX + 0.07f * sH;
                // Tall squared Muay Thai stance ready to check kicks & snap teeps/elbows; palms open-ready for plum clinch!
                rHand = new(-0.18f * sH, 1.50f * sH, 0.34f * sH);
                lHand = new(+0.16f * sH, 1.52f * sH, 0.44f * sH);
                rArmPole = NormalizeSafe(new(-0.62f, -0.70f, +0.35f), -Vector3.UnitY);
                lArmPole = NormalizeSafe(new(+0.62f, -0.70f, +0.35f), -Vector3.UnitY);
                hasBlade = false; lockTwoHand = false; lCurl = 0.45f; rCurl = 0.55f;
                break;

            case CombatGuardKind.WrestlingStance:
                // Low athletic Judo/Ringen stance: hips dropped deep, forward athletic pitch, elbows tight, hands active for grips!
                dropY = -0.22f * sH; pelvPitch = 20f * Deg; pelvYaw = -22f * Deg; spinePitch = 14f * Deg; chestPitch = 10f * Deg; chestYaw = 10f * Deg;
                leftFootZ = +0.34f * sH; rightFootZ = -0.32f * sH; stanceX = hipX + 0.12f * sH;
                rHand = new(-0.22f * sH, 1.10f * sH, 0.62f * sH);
                lHand = new(+0.22f * sH, 1.14f * sH, 0.68f * sH);
                rArmPole = NormalizeSafe(new(-0.55f, -0.76f, +0.34f), -Vector3.UnitY);
                lArmPole = NormalizeSafe(new(+0.55f, -0.76f, +0.34f), -Vector3.UnitY);
                hasBlade = false; lockTwoHand = false; lCurl = 0.38f; rCurl = 0.38f;
                break;
        }

        if (armed && grip == WeaponGripStyle.ReverseGrip)
            bladeDir = -bladeDir;
        if (armed && grip == WeaponGripStyle.OneHanded)
        {
            // Free off-hand held back-outward for balance & check (fencing/broadsword counterweight!)
            lockTwoHand = false;
            lHand = new(+0.26f * sH, 1.24f * sH, 0.14f * sH);
            lArmPole = NormalizeSafe(new(+0.78f, -0.45f, -0.42f), Vector3.UnitX);
            lCurl = 0.42f;
        }

        // Counter-rotate neck & head so eyes lock straight forward onto opponent (+Z) regardless of bladed torso!
        float totalTorsoPitch = pelvPitch + spinePitch + chestPitch;
        float totalTorsoYaw = pelvYaw + chestYaw;

        return new ParametricCombatSample
        {
            Active = true,
            PelvisOffset = new Vector3(0f, dropY, 0f),
            PelvisPitchRad = pelvPitch,
            PelvisYawRad = pelvYaw,
            SpinePitchRad = spinePitch,
            ChestPitchRad = chestPitch,
            ChestYawRad = chestYaw,
            NeckPitchRad = -totalTorsoPitch * 0.55f,
            NeckYawRad = -totalTorsoYaw * 0.55f,
            HeadPitchRad = -totalTorsoPitch * 0.40f,
            HeadYawRad = -totalTorsoYaw * 0.45f,
            DriveLegs = true,
            LeftFootGrounded = true,
            RightFootGrounded = true,
            LeftLeg = new ParametricCombatLimb
            {
                EndTarget = new Vector3(+stanceX, footY, leftFootZ),
                PoleDir = NormalizeSafe(new Vector3(+0.18f, 0.25f, 0.95f), Vector3.UnitZ),
            },
            RightLeg = new ParametricCombatLimb
            {
                EndTarget = new Vector3(-stanceX, footY, rightFootZ),
                PoleDir = NormalizeSafe(new Vector3(-0.18f, 0.25f, 0.95f), Vector3.UnitZ),
            },
            RightArm = new ParametricCombatLimb { EndTarget = rHand, PoleDir = rArmPole },
            LeftArm = new ParametricCombatLimb { EndTarget = lHand, PoleDir = lArmPole },
            HasBladeOrientation = hasBlade,
            BladeDir = bladeDir,
            EdgeNormal = edgeNorm,
            LockSupportToWeapon = lockTwoHand,
            SupportOffsetAlongBlade = supOff,
            LeftHandCurl = lCurl,
            RightHandCurl = rCurl,
        };
    }

    // =========================================================================================================
    // 2. SWORD STRIKES (Kinetic-Chain Hips -> Core -> Shoulders -> Blade with Exact Edge Alignment!)
    // =========================================================================================================

    private static ParametricCombatSample EvaluateSwordStrike(
        in ParametricCombatInput input, in ParametricCombatSample guard,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float p = Math.Clamp(input.Phase, 0f, 1f);
        float sH = hipY / 0.96f;

        // 3 kinetic phases:
        // 0.00..0.34 Windup (coil hips & load blade)
        // 0.34..0.68 Explosive Cut / Thrust (hips lead at 0.28, blade whips through center at 0.50 -> full extension at 0.68!)
        // 0.68..1.00 Follow-Through & smooth recovery back into guard
        float wCoil = Pulse(p, 0.00f, 0.30f, 0.48f);
        float cutU = Smooth01((p - 0.30f) / 0.36f); // 0 -> 1 across active strike
        float recW = Smooth01((p - 0.74f) / 0.26f); // 0 -> 1 ease back to guard
        // Hip/core kinetic lead: hips fire slightly ahead of the hands!
        float hipLeadU = Smooth01((p - 0.24f) / 0.34f);

        Vector3 coilHand, midHand, endHand;
        Vector3 coilBlade, midBlade, endBlade;
        Vector3 edgeNorm;
        float coilYaw, endYaw, stepZ;

        switch (input.Technique)
        {
            case CombatTechniqueKind.Zornhau:
            case CombatTechniqueKind.Kesagiri:
                // Crushing diagonal downward cleave from right shoulder (Vom Tag / Hasso) across centerline to full Langort extension!
                coilHand = new(-0.26f * sH, 1.64f * sH, 0.24f * sH);
                midHand  = new(-0.04f * sH, 1.32f * sH, 0.84f * sH); // Full athletic forward extension ahead of chest!
                endHand  = new(+0.22f * sH, 0.96f * sH, 0.68f * sH); // Crisp low-left Pflug follow-through ahead of hip!
                coilBlade = NormalizeSafe(new(-0.18f, +0.72f, -0.66f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.14f, +0.16f, +0.97f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.38f, -0.34f, +0.86f), Vector3.UnitZ);
                // True diagonal cutting edge aligned with the cut plane (+left, -down)!
                edgeNorm  = NormalizeSafe(new(+0.58f, -0.58f, +0.56f), Vector3.UnitZ);
                coilYaw = -34f * Deg; endYaw = +26f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.ShomenUchi:
                // Japanese Jodan overhead vertical cleave straight down centerline with upright Kendo spine & full arm extension!
                coilHand = new(-0.02f * sH, 1.84f * sH, 0.22f * sH);
                midHand  = new(-0.02f * sH, 1.38f * sH, 0.86f * sH);
                endHand  = new(-0.02f * sH, 1.04f * sH, 0.76f * sH);
                coilBlade = NormalizeSafe(new(0f, +0.64f, -0.76f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(0f, +0.26f, +0.96f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(0f, -0.04f, +0.99f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(0f, -0.96f, +0.26f), -Vector3.UnitY);
                coilYaw = -8f * Deg; endYaw = +4f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.Unterhau:
            case CombatTechniqueKind.GyakuKesa:
                // Rising diagonal cut from low right hip upward across centerline to high left!
                coilHand = new(-0.24f * sH, 0.90f * sH, 0.26f * sH);
                midHand  = new(-0.02f * sH, 1.24f * sH, 0.84f * sH);
                endHand  = new(+0.22f * sH, 1.56f * sH, 0.66f * sH);
                coilBlade = NormalizeSafe(new(-0.32f, -0.68f, +0.66f), -Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.12f, +0.16f, +0.98f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.38f, +0.66f, +0.64f), Vector3.UnitY);
                edgeNorm  = NormalizeSafe(new(+0.56f, +0.68f, +0.46f), Vector3.UnitY);
                coilYaw = -30f * Deg; endYaw = +28f * Deg; stepZ = 0.12f * sH;
                break;

            case CombatTechniqueKind.Mittelhau:
            case CombatTechniqueKind.Suihei:
                // Level horizontal waist/neck cut from right flank sweeping wide across front to left!
                coilHand = new(-0.38f * sH, 1.20f * sH, 0.22f * sH);
                midHand  = new(-0.02f * sH, 1.24f * sH, 0.86f * sH);
                endHand  = new(+0.36f * sH, 1.20f * sH, 0.56f * sH);
                coilBlade = NormalizeSafe(new(-0.78f, +0.06f, -0.62f), -Vector3.UnitX);
                midBlade  = NormalizeSafe(new(+0.06f, +0.04f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.82f, +0.04f, +0.56f), Vector3.UnitX);
                edgeNorm  = NormalizeSafe(new(+0.92f, +0.12f, -0.36f), Vector3.UnitX);
                coilYaw = -40f * Deg; endYaw = +36f * Deg; stepZ = 0.12f * sH;
                break;

            case CombatTechniqueKind.PommelStrike:
                // Close-range Mordhau/Pommel jolt: hilt drives sharply forward-up into opponent's visor!
                coilHand = new(-0.20f * sH, 1.12f * sH, 0.24f * sH);
                midHand  = new(-0.04f * sH, 1.40f * sH, 0.78f * sH);
                endHand  = new(+0.06f * sH, 1.44f * sH, 0.70f * sH);
                coilBlade = NormalizeSafe(new(-0.25f, +0.60f, -0.76f), -Vector3.UnitZ);
                midBlade  = NormalizeSafe(new(-0.15f, +0.45f, -0.88f), -Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(-0.10f, +0.40f, -0.91f), -Vector3.UnitZ);
                edgeNorm  = Vector3.UnitY;
                coilYaw = -22f * Deg; endYaw = +20f * Deg; stepZ = 0.10f * sH;
                break;

            default: // Stich / Tsuki (Explosive Longpoint Centerline Thrust!)
                coilHand = new(-0.14f * sH, 1.16f * sH, 0.28f * sH);
                midHand  = new(-0.04f * sH, 1.26f * sH, 0.84f * sH);
                endHand  = new(-0.02f * sH, 1.28f * sH, 0.90f * sH); // Deep forward lunge thrust!
                coilBlade = NormalizeSafe(new(+0.06f, +0.16f, +0.98f), Vector3.UnitZ);
                midBlade  = NormalizeSafe(new(+0.02f, +0.08f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(0f, +0.06f, +0.99f), Vector3.UnitZ);
                edgeNorm  = Vector3.UnitY;
                coilYaw = -28f * Deg; endYaw = +12f * Deg; stepZ = 0.18f * sH;
                break;
        }

        // Quadratic Bezier arc through coil -> extended mid-impact -> follow-through so blade sweeps a REAL circular arc!
        Vector3 handArc = QuadBezier(coilHand, midHand, endHand, cutU);
        Vector3 bladeArc = NormalizeSafe(QuadBezier(coilBlade, midBlade, endBlade, cutU), Vector3.UnitZ);

        // Smooth blend from guard -> coil -> strike -> guard
        float enterW = Smooth01(p / 0.24f);
        float strikeEnv = enterW * (1f - recW);

        var s = guard;
        float dynYaw = float.Lerp(coilYaw, endYaw, hipLeadU);
        s.PelvisYawRad = float.Lerp(guard.PelvisYawRad, dynYaw * 0.55f, strikeEnv);
        s.ChestYawRad = float.Lerp(guard.ChestYawRad, dynYaw * 0.45f, strikeEnv);
        // Upright athletic posture (Kenjutsu keeps spine vertical ~8-11 deg; Western leans ~12-16 deg) so shoulders never overrun hands!
        float cutPitchDeg = input.SwordStyle == SwordSchool.EasternKenjutsu ? (7f + 4f * cutU) : (10f + 5f * cutU);
        s.PelvisPitchRad = float.Lerp(guard.PelvisPitchRad, cutPitchDeg * Deg, strikeEnv);
        s.SpinePitchRad = float.Lerp(guard.SpinePitchRad, 4f * Deg, strikeEnv);
        s.ChestPitchRad = float.Lerp(guard.ChestPitchRad, 2f * Deg, strikeEnv);
        s.PelvisOffset = new Vector3(0f, guard.PelvisOffset.Y - 0.05f * cutU * strikeEnv * sH, stepZ * hipLeadU * strikeEnv);

        // Passing step / lunge forward footwork synced with Einmal (foot plants right as cut peaks!)
        s.RightLeg.EndTarget.Z = float.Lerp(guard.RightLeg.EndTarget.Z, guard.RightLeg.EndTarget.Z + stepZ * 0.85f, hipLeadU * strikeEnv);
        s.LeftLeg.EndTarget.Z = float.Lerp(guard.LeftLeg.EndTarget.Z, guard.LeftLeg.EndTarget.Z + stepZ * 0.35f, hipLeadU * strikeEnv);

        // Eyes stay locked onto target (+Z) throughout torso twist!
        float totalYaw = s.PelvisYawRad + s.ChestYawRad;
        float totalPitch = s.PelvisPitchRad + s.SpinePitchRad + s.ChestPitchRad;
        s.NeckYawRad = -totalYaw * 0.55f;
        s.HeadYawRad = -totalYaw * 0.45f;
        s.NeckPitchRad = -totalPitch * 0.55f;
        s.HeadPitchRad = -totalPitch * 0.40f;

        s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, handArc, strikeEnv);
        // Forward-downward elbow pole during extension keeps arms cleanly in front of chest (never tucked behind torso!)
        s.RightArm.PoleDir = NormalizeSafe(new Vector3(-0.74f, -0.54f + 0.30f * wCoil, +0.36f * cutU - 0.12f * wCoil), -Vector3.UnitX);
        s.LeftArm.PoleDir = NormalizeSafe(new Vector3(+0.74f, -0.54f + 0.30f * wCoil, +0.36f * cutU - 0.12f * wCoil), Vector3.UnitX);
        s.HasBladeOrientation = true;
        s.BladeDir = NormalizeSafe(Vector3.Lerp(guard.BladeDir, bladeArc, strikeEnv), Vector3.UnitZ);
        s.EdgeNormal = NormalizeSafe(Vector3.Lerp(guard.EdgeNormal, edgeNorm, strikeEnv), Vector3.UnitY);
        if (input.GripStyle == WeaponGripStyle.ReverseGrip) s.BladeDir = -s.BladeDir;
        s.RightHandCurl = 0.95f;
        return s;
    }

    // =========================================================================================================
    // 3. DRAW & STOW (Western Cross-Draw vs Eastern Iaido Nukitsuke Saya-Biki & Reverse Thumb-Guided Noto!)
    // =========================================================================================================

    private static ParametricCombatSample EvaluateDrawOrStow(
        in ParametricCombatInput input, in ParametricCombatSample guard,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float p = Math.Clamp(input.Phase, 0f, 1f);
        float sH = hipY / 0.96f;
        bool isStow = input.Technique == CombatTechniqueKind.StowWeapon;
        bool isIaido = input.Technique == CombatTechniqueKind.Nukitsuke || input.DrawStyle == WeaponDrawStyle.IaidoNukitsuke;

        // Scabbard mouth sits on left hip (+X = +0.20m, Y = 0.98m, Z = +0.16m) angled down-back (-Y, -Z)
        Vector3 scabbardMouth = new(+0.20f * sH, 0.98f * sH, 0.16f * sH);
        Vector3 boreAxis = NormalizeSafe(new(-0.32f, +0.44f, +0.84f), Vector3.UnitZ);

        var s = guard;
        s.HasBladeOrientation = true;
        s.LockSupportToWeapon = false; // Off-hand actively works the scabbard (saya-biki / koiguchi guide)!

        if (isIaido && !isStow)
        {
            // --- IAIDO NUKITSUKE (Saya-biki off-hand scabbard pullback + explosive horizontal draw-cut!) ---
            // 0.00..0.24: Drop hips deeply, right hand grips tsuka on left hip, left hand grips koiguchi
            // 0.24..0.56: SAYA-BIKI! Left hand pulls scabbard sharply BACK behind left hip while right hand whips blade forward-right!
            // 0.56..0.82: Explosive horizontal Nukitsuke slash across centerline to extended right follow-through!
            // 0.82..1.00: Crisp finish / Zanshin into Chudan!
            float gripU = Smooth01(p / 0.24f);
            float drawU = Smooth01((p - 0.24f) / 0.34f);
            float slashU = Smooth01((p - 0.50f) / 0.32f);
            float drop = (-0.18f * Smooth01(p / 0.45f) + 0.08f * Smooth01((p - 0.72f) / 0.28f)) * sH;

            Vector3 rGrip = scabbardMouth + boreAxis * 0.06f;
            Vector3 rExit = scabbardMouth + boreAxis * (0.50f * sH);
            Vector3 rSlashEnd = new(-0.56f * sH, 1.24f * sH, 0.64f * sH); // Wide right-front horizontal Nukitsuke Zanshin!

            s.PelvisOffset = new Vector3(0f, drop, 0.10f * drawU * sH);
            s.PelvisYawRad = float.Lerp(+18f * Deg, -28f * Deg, slashU);
            s.ChestYawRad = float.Lerp(+12f * Deg, -18f * Deg, slashU);
            s.PelvisPitchRad = 9f * Deg;
            s.SpinePitchRad = 3f * Deg;
            s.ChestPitchRad = 2f * Deg;
            s.RightLeg.EndTarget = new Vector3(-hipX - 0.08f * sH, footY, +0.34f * sH);
            s.LeftLeg.EndTarget = new Vector3(+hipX + 0.08f * sH, footY, -0.32f * sH);

            // Right hand: reach -> bore pull -> explosive horizontal whip out to right-front!
            s.RightArm.EndTarget = p < 0.24f
                ? Vector3.Lerp(new Vector3(-0.20f * sH, 1.02f * sH, 0.18f * sH), rGrip, gripU)
                : (p < 0.52f ? Vector3.Lerp(rGrip, rExit, drawU) : QuadBezier(rExit, new Vector3(-0.10f * sH, 1.26f * sH, 0.80f * sH), rSlashEnd, slashU));
            s.RightArm.PoleDir = NormalizeSafe(new(-0.76f, -0.46f, +0.44f), -Vector3.UnitX);

            // Left hand (SAYA-BIKI): grips scabbard mouth, then yanks sharply backward behind left hip!
            Vector3 sayaFront = scabbardMouth - boreAxis * 0.08f;
            Vector3 sayaBack = new(+0.28f * sH, 0.94f * sH, -0.16f * sH);
            s.LeftArm.EndTarget = Vector3.Lerp(sayaFront, sayaBack, Smooth01((p - 0.22f) / 0.36f));
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.80f, -0.36f, -0.48f), Vector3.UnitX);

            // Blade exits along bore then whips wide horizontal across the cut plane!
            Vector3 bSlashMid = NormalizeSafe(new(+0.06f, +0.06f, +0.99f), Vector3.UnitZ);
            Vector3 bSlashEnd = NormalizeSafe(new(-0.62f, +0.04f, +0.78f), Vector3.UnitZ);
            s.BladeDir = p < 0.50f ? boreAxis : NormalizeSafe(QuadBezier(boreAxis, bSlashMid, bSlashEnd, slashU), Vector3.UnitZ);
            s.EdgeNormal = NormalizeSafe(new(-0.85f, +0.35f, +0.38f), Vector3.UnitY);
        }
        else if (isIaido && isStow)
        {
            // --- IAIDO NOTO (Reverse thumb-guided koiguchi sheathing!) ---
            // 0.00..0.35: Right hand sweeps blade out to right-horizontal, spine facing left; left hand forms thumb V-funnel at koiguchi!
            // 0.35..0.68: Spine slides across left thumb funnel until kissaki drops cleanly into mouth!
            // 0.68..1.00: Right hand glides smoothly along bore until tsuba seats home with crisp click!
            float prepU = Smooth01(p / 0.35f);
            float guideU = Smooth01((p - 0.35f) / 0.33f);
            float seatU = Smooth01((p - 0.68f) / 0.32f);

            Vector3 rOut = new(-0.42f * sH, 1.18f * sH, 0.24f * sH);
            Vector3 rMouthLead = scabbardMouth + boreAxis * (0.44f * sH);
            Vector3 rSeated = scabbardMouth + boreAxis * 0.05f;

            s.PelvisOffset = new Vector3(0f, -0.08f * sH, 0f);
            s.PelvisYawRad = float.Lerp(-12f * Deg, +10f * Deg, guideU);
            s.ChestYawRad = float.Lerp(-8f * Deg, +12f * Deg, guideU);

            s.RightArm.EndTarget = p < 0.35f
                ? Vector3.Lerp(guard.RightArm.EndTarget, rOut, prepU)
                : (p < 0.68f ? Vector3.Lerp(rOut, rMouthLead, guideU) : Vector3.Lerp(rMouthLead, rSeated, seatU));
            s.LeftArm.EndTarget = scabbardMouth + new Vector3(0.02f, 0.02f, 0.03f); // Left thumb holding koiguchi funnel!
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.78f, -0.52f, -0.30f), Vector3.UnitX);

            s.BladeDir = p < 0.68f
                ? NormalizeSafe(Vector3.Lerp(new Vector3(-0.35f, -0.10f, +0.92f), -boreAxis, guideU), -boreAxis)
                : -boreAxis;
            s.EdgeNormal = Vector3.UnitY;
        }
        else if (!isStow)
        {
            // --- WESTERN CROSS-DRAW: Off-hand steadies scabbard mouth, right hand pulls cleanly along bore -> guard! ---
            float reachU = Smooth01(p / 0.26f);
            float pullU = Smooth01((p - 0.26f) / 0.44f);
            float guardU = Smooth01((p - 0.70f) / 0.30f);

            Vector3 rStart = new(-0.22f * sH, 0.96f * sH, 0.14f * sH);
            Vector3 rHilt = scabbardMouth + boreAxis * 0.06f;
            Vector3 rClear = scabbardMouth + boreAxis * (0.50f * sH);

            s.RightArm.EndTarget = p < 0.26f
                ? Vector3.Lerp(rStart, rHilt, reachU)
                : (p < 0.70f ? Vector3.Lerp(rHilt, rClear, pullU) : Vector3.Lerp(rClear, guard.RightArm.EndTarget, guardU));
            s.LeftArm.EndTarget = p < 0.70f
                ? scabbardMouth - boreAxis * 0.08f
                : Vector3.Lerp(scabbardMouth - boreAxis * 0.08f, guard.LeftArm.EndTarget, guardU);
            s.BladeDir = p < 0.70f ? boreAxis : NormalizeSafe(Vector3.Lerp(boreAxis, guard.BladeDir, guardU), Vector3.UnitZ);
            s.EdgeNormal = NormalizeSafe(Vector3.Lerp(Vector3.UnitY, guard.EdgeNormal, guardU), Vector3.UnitY);
        }
        else
        {
            // --- WESTERN STOW: Present tip above scabbard mouth -> slide cleanly down bore -> relax ---
            float aimU = Smooth01(p / 0.42f);
            float slideU = Smooth01((p - 0.42f) / 0.58f);
            Vector3 rClear = scabbardMouth + boreAxis * (0.48f * sH);
            Vector3 rHilt = scabbardMouth + boreAxis * 0.05f;
            s.RightArm.EndTarget = p < 0.42f ? Vector3.Lerp(guard.RightArm.EndTarget, rClear, aimU) : Vector3.Lerp(rClear, rHilt, slideU);
            s.LeftArm.EndTarget = scabbardMouth - boreAxis * 0.06f;
            s.BladeDir = p < 0.42f ? NormalizeSafe(Vector3.Lerp(guard.BladeDir, -boreAxis, aimU), -boreAxis) : -boreAxis;
            s.EdgeNormal = Vector3.UnitY;
        }

        float ty = s.PelvisYawRad + s.ChestYawRad;
        s.NeckYawRad = -ty * 0.55f;
        s.HeadYawRad = -ty * 0.45f;
        s.RightHandCurl = 0.90f;
        s.LeftHandCurl = 0.72f;
        return s;
    }

    // =========================================================================================================
    // 4. UNARMED STRIKES (Boxing Jab/Cross/Hook/Uppercut + Muay Thai Elbow/Knee/Teep/Roundhouse Kick!)
    // =========================================================================================================

    private static ParametricCombatSample EvaluateUnarmedStrike(
        in ParametricCombatInput input, in ParametricCombatSample guard,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float p = Math.Clamp(input.Phase, 0f, 1f);
        float sH = hipY / 0.96f;
        float snap = Pulse(p, 0.14f, 0.50f, 0.96f);      // Crisp punch/kick extension envelope
        float hipDrive = Pulse(p, 0.06f, 0.44f, 0.92f);  // Ground-up kinetic-chain hip lead!

        var s = guard;
        s.HasBladeOrientation = false;
        s.LockSupportToWeapon = false;
        s.LeftHandCurl = 0.96f;
        s.RightHandCurl = 0.96f;

        switch (input.Technique)
        {
            case CombatTechniqueKind.Jab:
                // Fast linear lead punch (+Z) while rear hand stays glued to right jaw!
                s.PelvisYawRad = float.Lerp(guard.PelvisYawRad, -42f * Deg, hipDrive);
                s.ChestYawRad = float.Lerp(guard.ChestYawRad, -14f * Deg, hipDrive);
                s.PelvisOffset.Z = +0.08f * hipDrive * sH;
                s.LeftArm.EndTarget = Vector3.Lerp(guard.LeftArm.EndTarget, new Vector3(+0.02f * sH, 1.44f * sH, 0.96f * sH), snap);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.62f, -0.64f, +0.44f), Vector3.UnitX);
                s.RightArm.EndTarget = new Vector3(-0.14f * sH, 1.44f * sH, 0.42f * sH); // Chin guard!
                s.RightArm.PoleDir = NormalizeSafe(new(-0.48f, -0.82f, +0.30f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.Cross:
                // Full ground-up Boxing Cross (ref_boxing_cross.jpg): rear heel peels up, hips snap +42 deg, rear arm drives FULL straight extension!
                s.PelvisYawRad = float.Lerp(-30f * Deg, +32f * Deg, hipDrive);
                s.ChestYawRad = float.Lerp(8f * Deg, +20f * Deg, hipDrive);
                s.PelvisPitchRad = float.Lerp(8f * Deg, 13f * Deg, hipDrive);
                s.SpinePitchRad = 4f * Deg;
                s.ChestPitchRad = 2f * Deg;
                s.PelvisOffset = new Vector3(0f, -0.11f * sH, +0.09f * hipDrive * sH);
                s.RightLeg.AnklePitchRad = 36f * Deg * hipDrive; // Rear heel peeled up driving torque!
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.16f * sH, 1.42f * sH, 0.40f * sH), new Vector3(-0.02f * sH, 1.46f * sH, 1.02f * sH), snap);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.68f, -0.58f, +0.44f), -Vector3.UnitX); // Elbow shoots straight forward behind fist!
                s.LeftArm.EndTarget = new Vector3(+0.18f * sH, 1.42f * sH, 0.42f * sH); // Lead hand glued to jaw!
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.48f, -0.82f, +0.30f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.LeadHook:
                // Tight 90-deg horizontal circular hook whipped by explosive hip rotation!
                s.PelvisYawRad = float.Lerp(-14f * Deg, -50f * Deg, hipDrive);
                s.ChestYawRad = float.Lerp(+6f * Deg, -24f * Deg, hipDrive);
                s.LeftArm.EndTarget = QuadBezier(
                    new Vector3(+0.44f * sH, 1.44f * sH, 0.44f * sH),
                    new Vector3(+0.22f * sH, 1.46f * sH, 0.78f * sH),
                    new Vector3(-0.18f * sH, 1.46f * sH, 0.66f * sH),
                    Smooth01((p - 0.16f) / 0.48f));
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.90f, +0.18f, +0.40f), Vector3.UnitX); // Elbow level with wrist!
                s.RightArm.EndTarget = new Vector3(-0.14f * sH, 1.44f * sH, 0.42f * sH);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.48f, -0.82f, +0.30f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.Uppercut:
                // Deep knee dip -> explosive upward hip drive -> vertical fist under chin!
                float dip = Pulse(p, 0.00f, 0.22f, 0.42f);
                s.PelvisOffset.Y = (-0.12f - 0.14f * dip) * sH;
                s.PelvisYawRad = float.Lerp(-32f * Deg, +24f * Deg, hipDrive);
                s.ChestYawRad = float.Lerp(0f, +18f * Deg, hipDrive);
                s.RightArm.EndTarget = QuadBezier(
                    new Vector3(-0.22f * sH, 0.96f * sH, 0.36f * sH),
                    new Vector3(-0.08f * sH, 1.28f * sH, 0.72f * sH),
                    new Vector3(-0.02f * sH, 1.62f * sH, 0.66f * sH),
                    Smooth01((p - 0.20f) / 0.45f));
                s.RightArm.PoleDir = NormalizeSafe(new(-0.28f, -0.88f, +0.38f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.ElbowSlash:
                // Muay Thai horizontal slashing elbow across the brow line!
                s.PelvisYawRad = float.Lerp(-28f * Deg, +36f * Deg, hipDrive);
                s.ChestYawRad = float.Lerp(6f * Deg, +22f * Deg, hipDrive);
                s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, new Vector3(+0.18f * sH, 1.44f * sH, 0.56f * sH), snap);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.46f, +0.24f, +0.86f), Vector3.UnitZ); // Elbow drives straight forward-inward!
                break;

            case CombatTechniqueKind.ClinchKnee:
                // Muay Thai Plum Clinch Knee: both hands pull opponent's head down toward chest while hips thrust explosively forward!
                s.PelvisOffset = new Vector3(0f, -0.04f * sH, +0.10f * snap * sH);
                s.PelvisPitchRad = -14f * Deg * snap; // Hips thrust forward, shoulders lean slightly back!
                s.SpinePitchRad = 2f * Deg;
                s.ChestPitchRad = 2f * Deg;
                s.NeckPitchRad = 10f * Deg * snap;
                s.HeadPitchRad = 8f * Deg * snap;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.04f * sH, footY, 0.02f);
                s.LeftLeg.AnklePitchRad = 22f * Deg * snap; // Up on ball of standing foot!
                s.RightFootGrounded = false;
                s.RightLeg.EndTarget = Vector3.Lerp(guard.RightLeg.EndTarget, new Vector3(-0.06f * sH, 0.88f * sH, 0.24f * sH), snap);
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.06f, +0.45f, +0.89f), Vector3.UnitZ); // Knee spear driven straight into ribs!
                s.RightLeg.AnklePitchRad = 48f * Deg * snap;
                s.LeftArm.EndTarget = new Vector3(+0.12f * sH, 1.46f * sH, 0.58f * sH);
                s.RightArm.EndTarget = new Vector3(-0.12f * sH, 1.46f * sH, 0.58f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.48f, -0.78f, +0.40f), -Vector3.UnitY);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.48f, -0.78f, +0.40f), -Vector3.UnitY);
                s.LeftHandCurl = 0.55f; s.RightHandCurl = 0.55f;
                break;

            case CombatTechniqueKind.TeepPushKick:
                // Muay Thai Lead Teep: chamber knee high -> snap heel/ball of foot straight forward (+Z) leaning torso back!
                float chamber = Pulse(p, 0.05f, 0.28f, 0.52f);
                s.PelvisPitchRad = -15f * Deg * snap;
                s.SpinePitchRad = -6f * Deg * snap;
                s.ChestPitchRad = 0f;
                s.NeckPitchRad = +14f * Deg * snap; // Keep chin tucked & eyes on opponent!
                s.HeadPitchRad = +10f * Deg * snap;
                s.LeftFootGrounded = false;
                s.RightLeg.EndTarget = new Vector3(-hipX - 0.04f * sH, footY, -0.06f * sH);
                Vector3 teepChamber = new(+0.10f * sH, 0.68f * sH, 0.36f * sH);
                Vector3 teepExtend = new(+0.04f * sH, 1.12f * sH, 0.88f * sH);
                s.LeftLeg.EndTarget = Vector3.Lerp(guard.LeftLeg.EndTarget, Vector3.Lerp(teepChamber, teepExtend, snap), MathF.Max(chamber, snap));
                s.LeftLeg.PoleDir = NormalizeSafe(new(+0.08f, +0.55f, +0.83f), Vector3.UnitZ);
                s.LeftLeg.AnklePitchRad = -18f * Deg * snap; // Ball/heel flexed forward!
                // Left arm whips downward-out as counterweight while right hand guards jaw cleanly!
                s.LeftArm.EndTarget = Vector3.Lerp(guard.LeftArm.EndTarget, new Vector3(+0.42f * sH, 0.98f * sH, +0.10f * sH), snap);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.85f, -0.45f, -0.25f), Vector3.UnitX);
                s.RightArm.EndTarget = new Vector3(-0.14f * sH, 1.48f * sH, 0.34f * sH);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.55f, -0.78f, +0.28f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.RoundhouseKick:
                // Muay Thai High Shin Roundhouse Kick (ref_roundhouse.jpg!):
                // Supporting foot pivots open, hips turn +72 deg sideways, torso counter-leans AWAY (+26 deg roll, -12 deg back pitch),
                // kicking leg extends STRAIGHT & LONG diagonally up-forward across target height, kicking-side arm whips outward-back!
                s.PelvisOffset = new Vector3(+0.08f * snap * sH, -0.04f * sH, +0.02f * snap * sH);
                s.PelvisYawRad = float.Lerp(-14f * Deg, +72f * Deg, hipDrive);
                s.PelvisPitchRad = -12f * Deg * snap; // Counter-lean AWAY from kick (never hunching forward over the leg!)
                s.PelvisRollRad = +26f * Deg * snap;  // Tilt upper body left to raise kicking hip high!
                s.SpinePitchRad = -4f * Deg * snap;
                s.ChestPitchRad = 0f;
                s.ChestYawRad = +12f * Deg * hipDrive;
                s.SpineRollRad = +12f * Deg * snap;
                s.NeckPitchRad = +12f * Deg * snap;
                s.HeadPitchRad = +8f * Deg * snap;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.04f * sH, footY, +0.04f * sH);
                s.LeftLeg.AnklePitchRad = 18f * Deg * snap;
                s.RightFootGrounded = false;
                Vector3 rhChamber = new(-0.44f * sH, 0.96f * sH, 0.34f * sH);
                Vector3 rhImpact  = new(-0.04f * sH, 1.38f * sH, 0.92f * sH); // Straight extended shin whip at rib/head height!
                s.RightLeg.EndTarget = Vector3.Lerp(guard.RightLeg.EndTarget, Vector3.Lerp(rhChamber, rhImpact, snap), hipDrive);
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.78f, +0.46f, +0.42f), -Vector3.UnitX); // Turned-over horizontal kicking knee!
                s.RightLeg.AnklePitchRad = 52f * Deg * snap; // Sleek plantarflexed instep/shin strike!
                // Iconic Muay Thai right-arm counterweight whip outward-back while left hand protects jaw cleanly!
                s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, new Vector3(-0.56f * sH, 1.18f * sH, -0.18f * sH), snap);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.88f, -0.40f, -0.25f), -Vector3.UnitX);
                s.LeftArm.EndTarget = new Vector3(+0.22f * sH, 1.46f * sH, 0.44f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.60f, -0.74f, +0.30f), Vector3.UnitX);
                s.LeftHandCurl = 0.28f; s.RightHandCurl = 0.25f;
                break;
        }

        // Keep head & eyes tracking opponent (+Z) throughout rotational strikes & kicks!
        float totalYaw = s.PelvisYawRad + s.ChestYawRad;
        s.NeckYawRad = -totalYaw * 0.55f;
        s.HeadYawRad = -totalYaw * 0.45f;
        return s;
    }

    // =========================================================================================================
    // 5. GRAPPLING & CLINCHING (Collar-Tie, Underhook, Judo O-Goshi Hip Throw, De-Ashi-Barai Sweep, Shove, Disarm)
    // =========================================================================================================

    private static ParametricCombatSample EvaluateClinch(
        in ParametricCombatInput input,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float p = Math.Clamp(input.Phase, 0f, 1f);
        float sH = hipY / 0.96f;
        float act = Pulse(p, 0.12f, 0.52f, 0.96f);

        // Low, strong wrestling/clinch base (ref_clinch.jpg: dropped hips, forward chest, chin tucked to temple!)
        var s = EvaluateGuard(CombatGuardKind.WrestlingStance, WeaponGripStyle.OneHanded, false, hipY, hipX, footY, shW, armLen, legLen);
        s.PelvisOffset = new Vector3(0f, -0.18f * sH, +0.06f * sH);
        s.PelvisPitchRad = 22f * Deg;
        s.SpinePitchRad = 14f * Deg;
        s.ChestPitchRad = 10f * Deg;
        s.NeckPitchRad = -18f * Deg;
        s.HeadPitchRad = -10f * Deg;

        switch (input.Technique)
        {
            case CombatTechniqueKind.CollarTieClinch:
                // Muay Thai Plum / Wrestling Collar Tie: right hand cups crown/neck, left controls opponent's bicep/collar, head tucked tight!
                s.RightArm.EndTarget = new Vector3(-0.08f * sH, 1.42f * sH, 0.78f * sH);
                s.LeftArm.EndTarget = new Vector3(+0.18f * sH, 1.32f * sH, 0.76f * sH);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.42f, -0.76f, +0.48f), -Vector3.UnitY); // Forearms tight inside collar!
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.42f, -0.76f, +0.48f), -Vector3.UnitY);
                s.LeftHandCurl = 0.65f; s.RightHandCurl = 0.65f;
                break;

            case CombatTechniqueKind.UnderhookClinch:
                // Wrestling / Ringen Over-Under Body Lock (ref_clinch.jpg): left underhook deep under armpit, right controlling wrist/tricep!
                s.PelvisPitchRad = 16f * Deg;
                s.SpinePitchRad = 10f * Deg;
                s.ChestPitchRad = 6f * Deg;
                s.PelvisYawRad = -18f * Deg;
                s.LeftArm.EndTarget = new Vector3(+0.10f * sH, 1.24f * sH, 0.76f * sH);
                s.RightArm.EndTarget = new Vector3(-0.22f * sH, 1.14f * sH, 0.70f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.68f, -0.60f, +0.42f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.68f, -0.60f, +0.42f), -Vector3.UnitX);
                s.LeftHandCurl = 0.72f; s.RightHandCurl = 0.80f;
                break;

            case CombatTechniqueKind.HipThrowOGoshi:
                // Judo O-Goshi (ref_ogoshi.jpg):
                // 0.00..0.44 Tsukuri (pivot 152 deg turning back into opponent's belly, drop hips DEEP below CoM, right arm wraps waist!)
                // 0.44..0.82 Kake (explosive leg extension hoisting opponent over hip fulcrum while pulling sleeve diagonally forward-down!)
                float entryU = Smooth01(p / 0.42f);
                float hoistU = Smooth01((p - 0.42f) / 0.38f);
                float hipDrop = float.Lerp(-0.34f, -0.10f, hoistU) * entryU * sH;
                s.PelvisOffset = new Vector3(0f, hipDrop, 0.10f * entryU * sH);
                s.PelvisYawRad = 152f * Deg * entryU; // Back turned cleanly into opponent's CoM (+Z)!
                s.PelvisPitchRad = float.Lerp(16f * Deg, 36f * Deg, hoistU) * entryU;
                s.SpinePitchRad = (10f + 12f * hoistU) * Deg;
                s.ChestPitchRad = 6f * Deg;
                s.ChestYawRad = 18f * Deg * hoistU;
                // Feet planted wide & parallel under dropped hips for maximum squat hoist power!
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.12f * sH, footY, +0.10f * sH);
                s.RightLeg.EndTarget = new Vector3(-hipX - 0.12f * sH, footY, -0.04f * sH);
                // In the 152-deg rotated frame, tori's chest faces -Z and opponent is behind tori's back (+Z):
                // Right arm wraps around opponent's waist (+Z side); left arm pulls opponent's sleeve downward-across in front of tori's chest (-Z)!
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.18f * sH, 1.18f * sH, +0.58f * sH), new Vector3(+0.12f * sH, 1.00f * sH, +0.28f * sH), entryU);
                s.RightArm.PoleDir = NormalizeSafe(new(+0.65f, -0.58f, +0.48f), Vector3.UnitX);
                s.LeftArm.EndTarget = Vector3.Lerp(new Vector3(+0.22f * sH, 1.24f * sH, +0.52f * sH), new Vector3(-0.20f * sH, 0.96f * sH, -0.46f * sH), MathF.Max(entryU * 0.65f, hoistU));
                s.LeftArm.PoleDir = NormalizeSafe(new(-0.55f, -0.64f, -0.54f), -Vector3.UnitX);
                s.LeftHandCurl = 0.88f; s.RightHandCurl = 0.85f;
                break;

            case CombatTechniqueKind.FootSweepDeAshi:
                // Judo De-Ashi-Barai Foot Sweep: hands steer/off-balance opponent's shoulders while right instep sweeps low across ankle!
                s.PelvisOffset = new Vector3(+0.06f * act * sH, -0.10f * sH, 0.02f * sH);
                s.PelvisPitchRad = 12f * Deg;
                s.SpinePitchRad = 6f * Deg;
                s.ChestPitchRad = 4f * Deg;
                s.PelvisYawRad = -16f * Deg + 40f * Deg * act;
                s.PelvisRollRad = +10f * Deg * act;
                s.RightFootGrounded = false;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.06f * sH, footY, +0.06f * sH);
                s.RightLeg.EndTarget = QuadBezier(
                    new Vector3(-0.34f * sH, footY + 0.04f, +0.18f * sH),
                    new Vector3(-0.02f * sH, footY + 0.08f, +0.62f * sH),
                    new Vector3(+0.34f * sH, footY + 0.14f, +0.52f * sH),
                    Smooth01((p - 0.16f) / 0.50f));
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.35f, 0.25f, 0.90f), Vector3.UnitZ);
                s.RightLeg.AnklePitchRad = 28f * Deg * act;
                // Steering wheel kuzushi pull with both hands clearly forward!
                s.LeftArm.EndTarget = new Vector3(+0.28f * sH, 1.24f * sH, 0.72f * sH);
                s.RightArm.EndTarget = new Vector3(-0.06f * sH, 1.38f * sH, 0.78f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.62f, -0.64f, +0.44f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.62f, -0.64f, +0.44f), -Vector3.UnitX);
                break;

            case CombatTechniqueKind.ClinchShove:
                // Explosive two-hand chest shove clearing space!
                s.PelvisOffset = new Vector3(0f, -0.14f * sH, +0.12f * act * sH);
                s.PelvisPitchRad = 14f * Deg;
                s.SpinePitchRad = 6f * Deg;
                s.ChestPitchRad = 4f * Deg;
                s.LeftArm.EndTarget = Vector3.Lerp(new Vector3(+0.18f * sH, 1.24f * sH, 0.42f * sH), new Vector3(+0.18f * sH, 1.34f * sH, 0.92f * sH), act);
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.18f * sH, 1.24f * sH, 0.42f * sH), new Vector3(-0.18f * sH, 1.34f * sH, 0.92f * sH), act);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.62f, -0.64f, +0.44f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.62f, -0.64f, +0.44f), -Vector3.UnitX);
                s.LeftHandCurl = 0.15f; s.RightHandCurl = 0.15f; // Open palm shove!
                break;

            case CombatTechniqueKind.WeaponStripDisarm:
                // Ringen / Jujutsu wrist-twist disarm: both hands trap opponent's weapon wrist and torque violently downward-outward!
                s.PelvisPitchRad = 14f * Deg;
                s.SpinePitchRad = 6f * Deg;
                s.PelvisYawRad = float.Lerp(-12f * Deg, +32f * Deg, act);
                s.LeftArm.EndTarget = Vector3.Lerp(new Vector3(+0.14f * sH, 1.32f * sH, 0.72f * sH), new Vector3(+0.34f * sH, 1.04f * sH, 0.66f * sH), act);
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.04f * sH, 1.34f * sH, 0.74f * sH), new Vector3(+0.22f * sH, 1.12f * sH, 0.70f * sH), act);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.62f, -0.64f, +0.44f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.62f, -0.64f, +0.44f), -Vector3.UnitX);
                s.LeftHandCurl = 0.90f; s.RightHandCurl = 0.90f;
                break;
        }

        return s;
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static ParametricCombatSample MirrorSample(in ParametricCombatSample s)
    {
        static Vector3 MX(Vector3 v) => new(-v.X, v.Y, v.Z);
        static ParametricCombatLimb ML(in ParametricCombatLimb l) => new() { EndTarget = MX(l.EndTarget), PoleDir = MX(l.PoleDir), AnklePitchRad = l.AnklePitchRad };

        return new ParametricCombatSample
        {
            Active = s.Active,
            PelvisOffset = MX(s.PelvisOffset),
            PelvisPitchRad = s.PelvisPitchRad,
            PelvisYawRad = -s.PelvisYawRad,
            PelvisRollRad = -s.PelvisRollRad,
            SpinePitchRad = s.SpinePitchRad,
            SpineYawRad = -s.SpineYawRad,
            SpineRollRad = -s.SpineRollRad,
            ChestPitchRad = s.ChestPitchRad,
            ChestYawRad = -s.ChestYawRad,
            ChestRollRad = -s.ChestRollRad,
            NeckPitchRad = s.NeckPitchRad,
            NeckYawRad = -s.NeckYawRad,
            HeadPitchRad = s.HeadPitchRad,
            HeadYawRad = -s.HeadYawRad,
            DriveLegs = s.DriveLegs,
            LeftFootGrounded = s.RightFootGrounded,
            RightFootGrounded = s.LeftFootGrounded,
            LeftLeg = ML(in s.RightLeg),
            RightLeg = ML(in s.LeftLeg),
            LeftArm = ML(in s.RightArm),
            RightArm = ML(in s.LeftArm),
            HasBladeOrientation = s.HasBladeOrientation,
            BladeDir = MX(s.BladeDir),
            EdgeNormal = MX(s.EdgeNormal),
            LockSupportToWeapon = s.LockSupportToWeapon,
            SupportOffsetAlongBlade = s.SupportOffsetAlongBlade,
            LeftHandCurl = s.RightHandCurl,
            RightHandCurl = s.LeftHandCurl,
        };
    }

    private static Vector3 QuadBezier(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float u = 1f - t;
        return u * u * a + 2f * u * t * b + t * t * c;
    }

    private static Vector3 NormalizeSafe(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;

    private static float Pulse(float u, float start, float peak, float end)
    {
        if (u <= start || u >= end) return 0f;
        return u <= peak
            ? Smooth01((u - start) / MathF.Max(1e-4f, peak - start))
            : 1f - Smooth01((u - peak) / MathF.Max(1e-4f, end - peak));
    }

    private static float Smooth01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }
}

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
    /// <summary>0..1 posture/edge sloppiness incurred when attempting an unfamiliar specialized style (0 = Nameless or mastered).</summary>
    public float FormSloppiness;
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

    // --- Live Scabbard Bore Coupling (shared single source of truth with ScabbardPhysicsSystem!) ---
    /// <summary>When true, ProceduralAnimationSystem aligns the sword's actual blade centerline origin (accounting for hand socket &amp; Grip offset) onto primary EndTarget.</summary>
    public bool AlignWeaponOriginToTarget;
    /// <summary>When true, primary weapon origin &amp; BladeDir lock directly onto the live hips-mounted scabbard bore ray at <see cref="LiveBoreDistance"/>.</summary>
    public bool PinBladeToLiveBore;
    /// <summary>Distance (m) from live scabbard mouth out along pullDir (0.090m = crossguard flush on mouth; 0.870m = tip completely clear!).</summary>
    public float LiveBoreDistance;
    /// <summary>When true (Iaido Noto mune-slide phase), aims BladeDir directly from primary EndTarget through the live scabbard mouth / left thumb V-bridge!</summary>
    public bool PinMuneToLiveMouth;
    /// <summary>When true, pins the off-hand directly onto the live scabbard mouth + pullDir * <see cref="OffHandMouthOffset"/>.</summary>
    public bool PinOffHandToLiveMouth;
    /// <summary>Signed offset (m) along pullDir from live scabbard mouth for the gripping off-hand (e.g. -0.04m on throat / 0.00m koiguchi thumb bridge).</summary>
    public float OffHandMouthOffset;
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
                 or CombatTechniqueKind.HipThrowOGoshi or CombatTechniqueKind.ShoulderThrowSeoiNage
                 or CombatTechniqueKind.OsotoGari or CombatTechniqueKind.FootSweepDeAshi
                 or CombatTechniqueKind.DoubleLegTakedown or CombatTechniqueKind.ArmDrag
                 or CombatTechniqueKind.ClinchShove or CombatTechniqueKind.WeaponStripDisarm)
        {
            result = EvaluateClinch(in input, hipY, hipX, footY, shW, armLen, legLen);
        }
        else if (input.Technique is CombatTechniqueKind.Jab or CombatTechniqueKind.Cross or CombatTechniqueKind.LeadHook
                 or CombatTechniqueKind.Uppercut or CombatTechniqueKind.NamelessHaymaker or CombatTechniqueKind.OverhandRight
                 or CombatTechniqueKind.BodyHook or CombatTechniqueKind.SpinningBackfist or CombatTechniqueKind.ElbowSlash
                 or CombatTechniqueKind.SpinningElbow or CombatTechniqueKind.ClinchKnee or CombatTechniqueKind.FlyingKnee
                 or CombatTechniqueKind.TeepPushKick or CombatTechniqueKind.RoundhouseKick
                 or CombatTechniqueKind.LowCalfKick or CombatTechniqueKind.SpinningBackKick)
        {
            result = EvaluateUnarmedStrike(in input, in guardSample, hipY, hipX, footY, shW, armLen, legLen);
        }
        else
        {
            result = EvaluateSwordStrike(in input, in guardSample, hipY, hipX, footY, shW, armLen, legLen);
        }

        // Unfamiliar specialized style cost: visibly looser posture, slightly off-angle edge alignment, and telegraphed guard drop!
        float slop = Math.Clamp(input.FormSloppiness, 0f, 1f);
        if (slop > 0.01f)
        {
            result.PelvisPitchRad += 4.5f * Deg * slop;
            result.SpinePitchRad += 3.5f * Deg * slop;
            result.RightArm.EndTarget.Y -= 0.04f * slop * (hipY / 0.96f);
            if (result.HasBladeOrientation)
            {
                // Slight mistimed edge roll (poor Hasuji / Schneid) until trained!
                Quaternion wobble = Quaternion.CreateFromAxisAngle(NormalizeSafe(result.BladeDir, Vector3.UnitZ), 14f * Deg * slop * MathF.Sin(input.Phase * MathF.Tau + 0.7f));
                result.EdgeNormal = NormalizeSafe(Vector3.Transform(result.EdgeNormal, wobble), Vector3.UnitY);
            }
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
            // --- UNIVERSAL "NAMELESS" FOUNDATION (All specialized movesets derive from this natural stance!) ---
            case CombatGuardKind.NamelessArmed:
                // Natural athletic mid-guard: moderate 18-deg blading, comfortable balanced footing, blade held intuitively mid-high!
                dropY = -0.09f * sH; pelvPitch = 7f * Deg; pelvYaw = -18f * Deg; spinePitch = 4f * Deg; chestPitch = 3f * Deg; chestYaw = 8f * Deg;
                leftFootZ = +0.24f * sH; rightFootZ = -0.22f * sH; stanceX = hipX + 0.06f * sH;
                rHand = new(-0.12f * sH, 1.14f * sH, 0.34f * sH);
                rArmPole = NormalizeSafe(new(-0.74f, -0.58f, +0.18f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(+0.10f, +0.52f, +0.85f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(-0.08f, +0.85f, -0.52f), Vector3.UnitY);
                break;

            case CombatGuardKind.NamelessUnarmed:
                // Instinctive natural street/brawler stance: looser hands up by chest/chin, balanced square footing!
                dropY = -0.08f * sH; pelvPitch = 6f * Deg; pelvYaw = -16f * Deg; spinePitch = 4f * Deg; chestPitch = 3f * Deg; chestYaw = 6f * Deg;
                leftFootZ = +0.22f * sH; rightFootZ = -0.20f * sH; stanceX = hipX + 0.06f * sH;
                rHand = new(-0.18f * sH, 1.32f * sH, 0.38f * sH);
                lHand = new(+0.18f * sH, 1.34f * sH, 0.46f * sH);
                rArmPole = NormalizeSafe(new(-0.56f, -0.78f, +0.26f), -Vector3.UnitY);
                lArmPole = NormalizeSafe(new(+0.56f, -0.78f, +0.26f), -Vector3.UnitY);
                hasBlade = false; lockTwoHand = false; lCurl = 0.78f; rCurl = 0.82f;
                break;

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
                // Low-mid centerline guard (Talhoffer): hilt held cleanly forward of right hip/ribs so pommel hand clears torso!
                dropY = -0.15f * sH; pelvPitch = 12f * Deg; pelvYaw = -34f * Deg; chestYaw = 16f * Deg;
                leftFootZ = +0.36f * sH; rightFootZ = -0.30f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(-0.14f * sH, 1.04f * sH, 0.38f * sH);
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

            case CombatGuardKind.Kron:
                // Crown high parry guard: hilt raised centered in front of forehead, crossguard catching overhead cuts!
                dropY = -0.12f * sH; pelvPitch = 8f * Deg; pelvYaw = -22f * Deg; chestYaw = 10f * Deg;
                leftFootZ = +0.30f * sH; rightFootZ = -0.26f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(-0.02f * sH, 1.62f * sH, 0.36f * sH);
                rArmPole = NormalizeSafe(new(-0.78f, -0.36f, +0.50f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(0.0f, +0.92f, +0.39f), Vector3.UnitY);
                edgeNorm = NormalizeSafe(new(0.0f, -0.39f, +0.92f), Vector3.UnitZ);
                break;

            case CombatGuardKind.Nebenhut:
                // Tail/Side guard: deeply bladed, hilt dropped behind right hip with point trailing low-back for explosive Unterhau!
                dropY = -0.16f * sH; pelvPitch = 12f * Deg; pelvYaw = -44f * Deg; chestYaw = 16f * Deg;
                leftFootZ = +0.36f * sH; rightFootZ = -0.30f * sH; stanceX = hipX + 0.10f * sH;
                rHand = new(-0.28f * sH, 0.90f * sH, 0.04f * sH);
                bladeDir = NormalizeSafe(new(-0.18f, -0.70f, -0.69f), -Vector3.UnitY);
                edgeNorm = NormalizeSafe(new(0.0f, +0.70f, -0.71f), Vector3.UnitY);
                break;

            case CombatGuardKind.Schrankhut:
                // Crossed low guard: hands crossed to left hip, point angled down-right deflecting low thrusts!
                dropY = -0.15f * sH; pelvPitch = 12f * Deg; pelvYaw = +26f * Deg; chestYaw = -12f * Deg;
                leftFootZ = -0.26f * sH; rightFootZ = +0.34f * sH; stanceX = hipX + 0.09f * sH;
                rHand = new(+0.22f * sH, 0.98f * sH, 0.30f * sH);
                bladeDir = NormalizeSafe(new(-0.34f, -0.62f, +0.70f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(+0.50f, +0.70f, +0.50f), Vector3.UnitY);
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

            case CombatGuardKind.Kasumi:
                // Mist high-cross Kenjutsu guard: hands raised by right temple, blade held nearly horizontal aiming past left brow!
                dropY = -0.09f * sH; pelvPitch = 5f * Deg; pelvYaw = -16f * Deg; spinePitch = 2f * Deg; chestPitch = 2f * Deg; chestYaw = 8f * Deg;
                leftFootZ = +0.26f * sH; rightFootZ = -0.24f * sH; stanceX = hipX + 0.06f * sH;
                rHand = new(-0.16f * sH, 1.56f * sH, 0.26f * sH);
                rArmPole = NormalizeSafe(new(-0.78f, -0.34f, +0.52f), -Vector3.UnitX);
                bladeDir = NormalizeSafe(new(+0.26f, -0.08f, +0.96f), Vector3.UnitZ);
                edgeNorm = NormalizeSafe(new(+0.92f, +0.34f, -0.20f), Vector3.UnitX);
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
            case CombatTechniqueKind.NamelessChop:
            case CombatTechniqueKind.Zornhau:
            case CombatTechniqueKind.Kesagiri:
                // Crushing diagonal downward cleave from right shoulder across centerline to full forward extension!
                coilHand = new(-0.26f * sH, 1.64f * sH, 0.24f * sH);
                midHand  = new(-0.04f * sH, 1.32f * sH, 0.84f * sH);
                endHand  = new(+0.22f * sH, 0.96f * sH, 0.68f * sH);
                coilBlade = NormalizeSafe(new(-0.18f, +0.72f, -0.66f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.14f, +0.16f, +0.97f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.38f, -0.34f, +0.86f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(+0.58f, -0.58f, +0.56f), Vector3.UnitZ);
                coilYaw = -34f * Deg; endYaw = +26f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.Zwerchhau:
                // German Meisterhau Helicopter / Thwart Cut: hands whip HIGH above brow sweeping blade horizontally across with thumb-grip short edge!
                coilHand = new(-0.22f * sH, 1.56f * sH, 0.26f * sH);
                midHand  = new(+0.02f * sH, 1.62f * sH, 0.72f * sH); // High overhead hand protection!
                endHand  = new(+0.26f * sH, 1.56f * sH, 0.56f * sH);
                coilBlade = NormalizeSafe(new(-0.82f, +0.18f, +0.54f), -Vector3.UnitX);
                midBlade  = NormalizeSafe(new(+0.10f, +0.04f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.88f, -0.06f, +0.46f), Vector3.UnitX);
                edgeNorm  = NormalizeSafe(new(+0.92f, -0.10f, -0.36f), Vector3.UnitX);
                coilYaw = -36f * Deg; endYaw = +34f * Deg; stepZ = 0.12f * sH;
                break;

            case CombatTechniqueKind.Krumphau:
                // German Crooked Cut: stepping off-line right while crossing forearms to beat opponent's blade sideways!
                coilHand = new(-0.24f * sH, 1.52f * sH, 0.28f * sH);
                midHand  = new(+0.14f * sH, 1.24f * sH, 0.80f * sH);
                endHand  = new(+0.28f * sH, 1.02f * sH, 0.64f * sH);
                coilBlade = NormalizeSafe(new(-0.35f, +0.76f, +0.54f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.52f, -0.22f, +0.82f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.62f, -0.44f, +0.65f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(+0.72f, -0.58f, +0.36f), Vector3.UnitX);
                coilYaw = -26f * Deg; endYaw = +38f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.Schielhau:
                // German Squinting Cut: crisp short-edge plunge from high right down through opponent's shoulder line!
                coilHand = new(-0.18f * sH, 1.66f * sH, 0.26f * sH);
                midHand  = new(-0.02f * sH, 1.44f * sH, 0.84f * sH);
                endHand  = new(+0.08f * sH, 1.24f * sH, 0.78f * sH);
                coilBlade = NormalizeSafe(new(-0.12f, +0.82f, -0.56f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.06f, -0.10f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.16f, -0.28f, +0.94f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(+0.38f, -0.88f, +0.26f), -Vector3.UnitY);
                coilYaw = -24f * Deg; endYaw = +20f * Deg; stepZ = 0.15f * sH;
                break;

            case CombatTechniqueKind.Mordhau:
                // Murder-Stroke (Mordhau): blade held clearly out in front with inverted grip, swinging heavy crossguard/pommel downward!
                coilHand = new(-0.20f * sH, 1.72f * sH, 0.34f * sH);
                midHand  = new(-0.04f * sH, 1.38f * sH, 0.84f * sH);
                endHand  = new(+0.12f * sH, 1.04f * sH, 0.70f * sH);
                coilBlade = NormalizeSafe(new(-0.34f, -0.78f, +0.52f), -Vector3.UnitY);
                midBlade  = NormalizeSafe(new(-0.42f, -0.62f, +0.66f), -Vector3.UnitY);
                endBlade  = NormalizeSafe(new(-0.26f, -0.34f, +0.90f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(0f, -0.92f, +0.38f), -Vector3.UnitY);
                coilYaw = -30f * Deg; endYaw = +24f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.Scheitelhau:
            case CombatTechniqueKind.ShomenUchi:
                // Vertical overhead scalp/men cleave straight down centerline with upright spine & full arm extension!
                coilHand = new(-0.02f * sH, 1.84f * sH, 0.22f * sH);
                midHand  = new(-0.02f * sH, 1.38f * sH, 0.86f * sH);
                endHand  = new(-0.02f * sH, 1.04f * sH, 0.76f * sH);
                coilBlade = NormalizeSafe(new(0f, +0.64f, -0.76f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(0f, +0.26f, +0.96f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(0f, -0.04f, +0.99f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(0f, -0.96f, +0.26f), -Vector3.UnitY);
                coilYaw = -8f * Deg; endYaw = +4f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.KoteUchi:
                // Kendo lightning wrist-snap strike: minimal telegraph, crisp tight drop straight onto opponent's forearm!
                coilHand = new(-0.04f * sH, 1.46f * sH, 0.42f * sH);
                midHand  = new(-0.02f * sH, 1.24f * sH, 0.84f * sH);
                endHand  = new(-0.02f * sH, 1.12f * sH, 0.80f * sH);
                coilBlade = NormalizeSafe(new(0f, +0.76f, +0.65f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(0f, +0.10f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(0f, -0.10f, +0.99f), Vector3.UnitZ);
                edgeNorm  = NormalizeSafe(new(0f, -0.98f, +0.18f), -Vector3.UnitY);
                coilYaw = -6f * Deg; endYaw = +4f * Deg; stepZ = 0.12f * sH;
                break;

            case CombatTechniqueKind.DoUchi:
                // Kendo low torso/rib sweep: drop hips, whip blade horizontally across waist level from high-right to low-left!
                coilHand = new(-0.28f * sH, 1.44f * sH, 0.24f * sH);
                midHand  = new(-0.04f * sH, 1.06f * sH, 0.84f * sH);
                endHand  = new(+0.32f * sH, 0.96f * sH, 0.56f * sH);
                coilBlade = NormalizeSafe(new(-0.56f, +0.58f, +0.58f), Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.18f, -0.04f, +0.98f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.86f, -0.06f, +0.50f), Vector3.UnitX);
                edgeNorm  = NormalizeSafe(new(+0.92f, -0.22f, -0.32f), Vector3.UnitX);
                coilYaw = -36f * Deg; endYaw = +38f * Deg; stepZ = 0.14f * sH;
                break;

            case CombatTechniqueKind.NamelessRising:
            case CombatTechniqueKind.Unterhau:
            case CombatTechniqueKind.GyakuKesa:
            case CombatTechniqueKind.Kiriage:
                // Rising cut from low hip upward across centerline to high guard!
                coilHand = new(-0.24f * sH, 0.90f * sH, 0.26f * sH);
                midHand  = new(-0.02f * sH, 1.24f * sH, 0.84f * sH);
                endHand  = new(+0.22f * sH, 1.56f * sH, 0.66f * sH);
                coilBlade = NormalizeSafe(new(-0.32f, -0.68f, +0.66f), -Vector3.UnitY);
                midBlade  = NormalizeSafe(new(+0.12f, +0.16f, +0.98f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(+0.38f, +0.66f, +0.64f), Vector3.UnitY);
                edgeNorm  = NormalizeSafe(new(+0.56f, +0.68f, +0.46f), Vector3.UnitY);
                coilYaw = -30f * Deg; endYaw = +28f * Deg; stepZ = 0.12f * sH;
                break;

            case CombatTechniqueKind.NamelessSweep:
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

            case CombatTechniqueKind.KatateTsuki:
                // Explosive one-handed extended throat thrust (left arm whips back for counterbalance & extra 20cm reach!)
                coilHand = new(-0.14f * sH, 1.18f * sH, 0.30f * sH);
                midHand  = new(-0.04f * sH, 1.32f * sH, 0.94f * sH);
                endHand  = new(-0.02f * sH, 1.34f * sH, 1.00f * sH);
                coilBlade = NormalizeSafe(new(+0.04f, +0.14f, +0.99f), Vector3.UnitZ);
                midBlade  = NormalizeSafe(new(0f, +0.06f, +0.99f), Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(0f, +0.04f, +0.99f), Vector3.UnitZ);
                edgeNorm  = Vector3.UnitY;
                coilYaw = -32f * Deg; endYaw = +34f * Deg; stepZ = 0.18f * sH;
                break;

            case CombatTechniqueKind.PommelStrike:
                // Close-range Pommel jolt: hilt drives sharply forward-up into opponent's visor!
                coilHand = new(-0.20f * sH, 1.12f * sH, 0.24f * sH);
                midHand  = new(-0.04f * sH, 1.40f * sH, 0.78f * sH);
                endHand  = new(+0.06f * sH, 1.44f * sH, 0.70f * sH);
                coilBlade = NormalizeSafe(new(-0.25f, +0.60f, -0.76f), -Vector3.UnitZ);
                midBlade  = NormalizeSafe(new(-0.15f, +0.45f, -0.88f), -Vector3.UnitZ);
                endBlade  = NormalizeSafe(new(-0.10f, +0.40f, -0.91f), -Vector3.UnitZ);
                edgeNorm  = Vector3.UnitY;
                coilYaw = -22f * Deg; endYaw = +20f * Deg; stepZ = 0.10f * sH;
                break;

            default: // NamelessThrust / Stich / Tsuki (Explosive Longpoint Centerline Thrust!)
                coilHand = new(-0.14f * sH, 1.16f * sH, 0.28f * sH);
                midHand  = new(-0.04f * sH, 1.26f * sH, 0.84f * sH);
                endHand  = new(-0.02f * sH, 1.28f * sH, 0.90f * sH);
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

        // Cylindrical front-of-torso wrapping so entry and recovery arcs sweep cleanly around the chest instead of chording through the ribcage!
        s.RightArm.EndTarget = TorsoAvoidance.BlendAroundTorso(
            guard.RightArm.EndTarget, handArc, strikeEnv, new Vector3(0f, 0f, 0.04f * sH), shW * 1.48f);
        // Forward-downward elbow pole during extension keeps arms cleanly in front of chest (never tucked behind torso!)
        s.RightArm.PoleDir = NormalizeSafe(new Vector3(-0.74f, -0.54f + 0.30f * wCoil, +0.36f * cutU - 0.12f * wCoil), -Vector3.UnitX);
        s.LeftArm.PoleDir = NormalizeSafe(new Vector3(+0.74f, -0.54f + 0.30f * wCoil, +0.36f * cutU - 0.12f * wCoil), Vector3.UnitX);
        s.HasBladeOrientation = true;
        s.BladeDir = NormalizeSafe(Vector3.Lerp(guard.BladeDir, bladeArc, strikeEnv), Vector3.UnitZ);
        s.EdgeNormal = NormalizeSafe(Vector3.Lerp(guard.EdgeNormal, edgeNorm, strikeEnv), Vector3.UnitY);
        if (input.GripStyle == WeaponGripStyle.ReverseGrip) s.BladeDir = -s.BladeDir;
        if (input.Technique == CombatTechniqueKind.KatateTsuki)
        {
            s.LockSupportToWeapon = false;
            s.LeftArm.EndTarget = Vector3.Lerp(guard.LeftArm.EndTarget, new Vector3(+0.38f * sH, 1.06f * sH, -0.22f * sH), cutU * strikeEnv);
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.78f, -0.45f, -0.42f), Vector3.UnitX);
        }
        s.RightHandCurl = 0.95f;
        return s;
    }

    // =========================================================================================================
    // 3. DRAW & STOW (Authentic Left-Hip Western Cross-Draw/Stow & Eastern Iaido Nukitsuke Saya-Biki / Noto!)
    //    Uses ScabbardPhysicsModel.ComputeActiveDrawControl as a SINGLE SOURCE OF TRUTH with ScabbardPhysicsSystem
    //    so the sword blade stays 100% collinear inside the live scabbard bore (0.090m guard-flush .. 0.870m tip-clear)!
    // =========================================================================================================

    private static ParametricCombatSample EvaluateDrawOrStow(
        in ParametricCombatInput input, in ParametricCombatSample guard,
        float hipY, float hipX, float footY, float shW, float armLen, float legLen)
    {
        float p = Math.Clamp(input.Phase, 0f, 1f);
        float sH = hipY / 0.96f;
        bool isStow = input.Technique == CombatTechniqueKind.StowWeapon;
        bool isIaido = input.Technique == CombatTechniqueKind.Nukitsuke || input.DrawStyle == WeaponDrawStyle.IaidoNukitsuke;

        // Exact Sword.yml dimensions: Crossguard at Z = +0.090m (flush with mouth when seated), Tip at Z = +0.855m -> clears at 0.875m!
        const float GuardFlushDist = 0.090f;
        const float TipClearDist = 0.875f;

        // Compute fallback character-space scabbard mouth & extraction bore from the EXACT shared ScabbardPhysicsModel!
        // (At runtime on a live rig, ProceduralAnimationSystem.Combat reads the exact posed hips bone matrix using this same ctrl!)
        var ctrl = ScabbardPhysicsModel.ComputeActiveDrawControl(input.Technique, input.DrawStyle, p, mirror: false);

        // Shared exact scabbard mouth & bore pull vector (matching ScabbardPhysicsSystem + Waist socket fit!)
        static (Vector3 Mouth, Vector3 PullDir) ComputeScabbardBore(
            float baseHipY, Vector3 pelOff, float pelYaw, float pelPitch, in ScabbardHandControl sc)
        {
            Quaternion qPel = Quaternion.Normalize(Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, pelPitch),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, pelYaw)));
            Vector3 hipPos = new Vector3(0f, baseHipY, 0f) + pelOff;
            // Default Waist socket fit (PlayerEntity.yml): offset=(0, 0.1227, 0), scale=(1.275, 1.0, 1.3)
            Vector3 piecePos = hipPos + Vector3.Transform(new Vector3(0f, 0.1227f, 0f), qPel);
            Vector3 scaledHinge = (ScabbardPhysicsModel.DefaultHingeLocal + sc.HingeShiftLocal) * new Vector3(1.275f, 1.0f, 1.3f);
            Vector3 hingePos = piecePos + Vector3.Transform(scaledHinge, qPel);
            Quaternion deltaRot = ScabbardPhysicsModel.ComposeDeltaRotation(sc.PitchRad, sc.RollRad, sc.YawRad);
            Quaternion scabbardRot = Quaternion.Normalize(Quaternion.Concatenate(deltaRot, qPel));
            Vector3 mouth = hingePos + Vector3.Transform(ScabbardPhysicsModel.MouthOffsetLocal, scabbardRot);
            Vector3 pullDir = NormalizeSafe(Vector3.Transform(-ScabbardPhysicsModel.RestTubeDirLocal, scabbardRot), Vector3.UnitZ);
            return (mouth, pullDir);
        }

        var s = guard;
        s.HasBladeOrientation = true;
        s.AlignWeaponOriginToTarget = true;
        s.LockSupportToWeapon = false;

        if (isIaido && !isStow)
        {
            // --- EASTERN IAIDO NUKITSUKE (Ref: real_iaido_1..3.jpg, Iaido_drawing_06..09.jpg) ---
            // 0.00..0.20: Koiguchi-o-kiru — drop hips into low stance, left hand wraps koiguchi at front-left waist,
            //             right hand acquires tsuka cleanly IN FRONT of belly (zero torso clipping)!
            // 0.20..0.56: SAYA-BIKI! Left hand yanks scabbard 0.21m back along belt while right hand extracts blade
            //             100% collinearly along the live bore from 0.090m (seated) -> 0.875m (sayabanare)!
            // 0.56..0.86: Explosive horizontal Nukitsuke draw-cut sweeping right-front with hip drive (+10° -> -22°)!
            // 0.86..1.00: Crisp Zanshin extension with left fist anchored on horizontal saya at left hip!
            float gripU = Smooth01(p / 0.20f);
            float drawU = Smooth01((p - 0.20f) / 0.36f);
            float slashU = Smooth01((p - 0.56f) / 0.30f);
            float drop = (-0.17f * Smooth01(p / 0.40f) + 0.06f * Smooth01((p - 0.78f) / 0.22f)) * sH;

            s.PelvisOffset = new Vector3(0f, drop, (0.01f + 0.02f * drawU) * sH);
            s.PelvisYawRad = float.Lerp(+8f * Deg, -22f * Deg, slashU);
            s.ChestYawRad = float.Lerp(+8f * Deg, -22f * Deg, slashU);
            s.PelvisPitchRad = 9f * Deg;
            s.SpinePitchRad = 3f * Deg;
            s.ChestPitchRad = 2f * Deg;
            s.RightLeg.EndTarget = new Vector3(-hipX - 0.08f * sH, footY, +0.34f * sH);
            s.LeftLeg.EndTarget = new Vector3(+hipX + 0.08f * sH, footY, -0.32f * sH);

            var (mouth, pullDir) = ComputeScabbardBore(hipY, s.PelvisOffset, s.PelvisYawRad, s.PelvisPitchRad, in ctrl);
            float boreDist = float.Lerp(GuardFlushDist, TipClearDist, drawU);

            Vector3 rHilt = mouth + pullDir * GuardFlushDist;
            Vector3 rClear = mouth + pullDir * TipClearDist;
            Vector3 rSlashEnd = new(-0.56f * sH, 1.18f * sH, 0.58f * sH);

            if (p < 0.56f)
            {
                s.PinBladeToLiveBore = true;
                s.LiveBoreDistance = p < 0.20f ? GuardFlushDist : boreDist;
                s.RightArm.EndTarget = p < 0.20f
                    ? Vector3.Lerp(new Vector3(-0.14f * sH, (hipY + drop) + 0.08f * sH, 0.26f * sH), rHilt, gripU)
                    : (mouth + pullDir * boreDist);
                s.BladeDir = -pullDir;
                s.EdgeNormal = Vector3.UnitY;
            }
            else
            {
                s.PinBladeToLiveBore = false;
                Vector3 rSlashMid = new(-0.24f * sH, 1.18f * sH, 0.72f * sH);
                s.RightArm.EndTarget = QuadBezier(rClear, rSlashMid, rSlashEnd, slashU);
                Vector3 bClear = -pullDir;
                Vector3 bSlashMid = NormalizeSafe(new(+0.06f, +0.04f, +0.99f), Vector3.UnitZ);
                Vector3 bSlashEnd = NormalizeSafe(new(-0.62f, +0.02f, +0.78f), Vector3.UnitZ);
                s.BladeDir = NormalizeSafe(QuadBezier(bClear, bSlashMid, bSlashEnd, slashU), Vector3.UnitZ);
                s.EdgeNormal = NormalizeSafe(Vector3.Lerp(Vector3.UnitY, new Vector3(-0.85f, +0.35f, +0.38f), slashU), Vector3.UnitY);
            }

            // Push right elbow cleanly OUTWARD & FORWARD (-X, +Z) during cross-body hip grab so upper arm NEVER grazes ribs!
            Vector3 rPoleHip = NormalizeSafe(new(-0.72f, -0.22f, +0.66f), -Vector3.UnitX);
            Vector3 rPoleOut = NormalizeSafe(new(-0.80f, -0.32f, +0.50f), -Vector3.UnitX);
            s.RightArm.PoleDir = NormalizeSafe(Vector3.Lerp(rPoleHip, rPoleOut, Smooth01((p - 0.22f) / 0.34f)), Vector3.UnitZ);

            // Left hand physically grips the live koiguchi mouth the ENTIRE Saya-biki & Zanshin (ref: real_iaido_3.jpg)!
            s.PinOffHandToLiveMouth = true;
            s.OffHandMouthOffset = -0.02f;
            s.LeftArm.EndTarget = mouth + pullDir * s.OffHandMouthOffset;
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.34f, -0.46f), Vector3.UnitX);
        }
        else if (isIaido && isStow)
        {
            // --- EASTERN IAIDO NOTO (Ref: real_iaido_4.jpg & real_iaido_5.jpg, Iaido_drawing_07.jpg) ---
            // 0.00..0.24: Bring blade flat/horizontal across front so mune (spine near guard) contacts left thumb/index V at koiguchi!
            // 0.24..0.58: MUNE SLIDE! Right arm sweeps WIDE RIGHT-FRONT while BladeDir stays LOCKED through the
            //             live koiguchi mouth until right hand reaches TipClearDist (0.875m) and kissaki drops into mouth!
            // 0.58..1.00: BILATERAL BORE SEATING! Blade locks collinearly inside bore (0.875m -> 0.090m) while left hand
            //             pushes saya forward to front-left waist until tsuba clicks cleanly home (real_iaido_5.jpg)!
            float prepU = Smooth01(p / 0.24f);
            float muneU = Smooth01((p - 0.24f) / 0.34f);
            float seatU = Smooth01((p - 0.58f) / 0.42f);

            s.PelvisOffset = new Vector3(0f, -0.07f * sH, 0f);
            s.PelvisYawRad = float.Lerp(-16f * Deg, +6f * Deg, Smooth01((p - 0.35f) / 0.60f));
            s.ChestYawRad = float.Lerp(-12f * Deg, +6f * Deg, Smooth01((p - 0.35f) / 0.60f));
            s.PelvisPitchRad = 5f * Deg;
            s.RightLeg.EndTarget = new Vector3(-hipX - 0.05f * sH, footY, +0.20f * sH);
            s.LeftLeg.EndTarget = new Vector3(+hipX + 0.05f * sH, footY, -0.18f * sH);

            var (mouth, pullDir) = ComputeScabbardBore(hipY, s.PelvisOffset, s.PelvisYawRad, s.PelvisPitchRad, in ctrl);

            // Start of mune slide: clearly IN FRONT of belly (Z >= +0.40 m) so horizontal blade clears belt buckle cleanly!
            Vector3 rMuneStart = mouth + pullDir * 0.28f + new Vector3(-0.08f * sH, +0.05f * sH, +0.22f * sH);
            Vector3 rTipEntry = mouth + pullDir * TipClearDist;
            Vector3 rSeated = mouth + pullDir * GuardFlushDist;

            if (p < 0.24f)
            {
                s.PinMuneToLiveMouth = true;
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.26f * sH, 1.18f * sH, 0.50f * sH), rMuneStart, prepU);
                s.BladeDir = NormalizeSafe(mouth - s.RightArm.EndTarget, -pullDir);
                s.EdgeNormal = Vector3.Normalize(new Vector3(0f, +0.35f, +0.94f)); // Edge turned safely away/flat during mune contact!
            }
            else if (p < 0.58f)
            {
                // Right arm sweeps smoothly wide right-front along the mune until kissaki drops straight into liveMouth (real_iaido_4.jpg)!
                s.PinMuneToLiveMouth = true;
                s.RightArm.EndTarget = Vector3.Lerp(rMuneStart, rTipEntry, muneU);
                s.BladeDir = NormalizeSafe(mouth - s.RightArm.EndTarget, -pullDir);
                s.EdgeNormal = Vector3.Normalize(Vector3.Lerp(new Vector3(0f, +0.35f, +0.94f), Vector3.UnitY, muneU));
            }
            else
            {
                // Tip has entered koiguchi -> 100% collinear linear bore glide until tsuba seats flush (real_iaido_5.jpg)!
                s.PinBladeToLiveBore = true;
                s.LiveBoreDistance = float.Lerp(TipClearDist, GuardFlushDist, seatU);
                s.RightArm.EndTarget = Vector3.Lerp(rTipEntry, rSeated, seatU);
                s.BladeDir = -pullDir;
                s.EdgeNormal = Vector3.UnitY;
            }

            Vector3 rPoleWide = NormalizeSafe(new(-0.76f, -0.32f, +0.56f), -Vector3.UnitX);
            Vector3 rPoleHip = NormalizeSafe(new(-0.72f, -0.22f, +0.66f), -Vector3.UnitX);
            s.RightArm.PoleDir = NormalizeSafe(Vector3.Lerp(rPoleWide, rPoleHip, seatU), Vector3.UnitZ);
            s.PinOffHandToLiveMouth = true;
            s.OffHandMouthOffset = 0.00f; // Left thumb & index form V-funnel right on the koiguchi mouth!
            s.LeftArm.EndTarget = mouth;
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.80f, -0.46f, -0.38f), Vector3.UnitX);
        }
        else if (!isStow)
        {
            // --- WESTERN / HEMA LEFT-HIP CROSS-DRAW (Ref: western_draw_2.jpg) ---
            // 0.00..0.20: Left hand grasps left-hip scabbard throat at front-left waist; right hand acquires hilt cleanly IN FRONT of belly!
            // 0.20..0.64: Counter-pull! Left hand pulls scabbard back while right arm draws HIGH UP-RIGHT-FORWARD along ONE
            //             unbroken steep diagonal bore line to shoulder/head height (0.875m, matching western_draw_2.jpg)!
            // 0.64..1.00: Blade clears throat -> arcs cleanly into active Western guard as left hand swings FORWARD onto pommel!
            float reachU = Smooth01(p / 0.20f);
            float pullU = Smooth01((p - 0.20f) / 0.44f);
            float guardU = Smooth01((p - 0.64f) / 0.36f);

            s.PelvisOffset = new Vector3(0f, (-0.07f + 0.02f * guardU) * sH, 0.03f * pullU * sH);
            s.PelvisYawRad = float.Lerp(+6f * Deg, guard.PelvisYawRad, guardU);
            s.ChestYawRad = float.Lerp(+8f * Deg, guard.ChestYawRad, guardU);
            s.PelvisPitchRad = 5f * Deg;
            s.RightLeg.EndTarget = new Vector3(-hipX - 0.05f * sH, footY, -0.18f * sH);
            s.LeftLeg.EndTarget = new Vector3(+hipX + 0.05f * sH, footY, +0.26f * sH);

            var (mouth, pullDir) = ComputeScabbardBore(hipY, s.PelvisOffset, s.PelvisYawRad, s.PelvisPitchRad, in ctrl);
            float boreDist = float.Lerp(GuardFlushDist, TipClearDist, pullU);
            Vector3 rHilt = mouth + pullDir * GuardFlushDist;
            Vector3 rClear = mouth + pullDir * TipClearDist;

            if (p < 0.64f)
            {
                s.PinBladeToLiveBore = true;
                s.LiveBoreDistance = p < 0.20f ? GuardFlushDist : boreDist;
                s.RightArm.EndTarget = p < 0.20f
                    ? Vector3.Lerp(new Vector3(-0.14f * sH, (hipY + s.PelvisOffset.Y) + 0.14f * sH, +0.26f * sH), rHilt, reachU)
                    : (mouth + pullDir * boreDist);
                s.BladeDir = -pullDir;
                s.EdgeNormal = Vector3.UnitY;
            }
            else
            {
                s.PinBladeToLiveBore = false;
                s.AlignWeaponOriginToTarget = false;
                Vector3 rArcMid = Vector3.Lerp(rClear, guard.RightArm.EndTarget, 0.5f) + new Vector3(-0.08f * sH, +0.06f * sH, +0.10f * sH);
                s.RightArm.EndTarget = QuadBezier(rClear, rArcMid, guard.RightArm.EndTarget, guardU);
                Vector3 bClearArc = NormalizeSafe(new(-0.08f, +0.42f, +0.90f), Vector3.UnitZ);
                s.BladeDir = NormalizeSafe(QuadBezier(-pullDir, bClearArc, guard.BladeDir, guardU), Vector3.UnitZ);
                s.EdgeNormal = NormalizeSafe(Vector3.Lerp(Vector3.UnitY, guard.EdgeNormal, guardU), Vector3.UnitY);
            }

            Vector3 rPoleHip = NormalizeSafe(new(-0.72f, -0.22f, +0.66f), -Vector3.UnitX);
            Vector3 rPoleHigh = NormalizeSafe(new(-0.78f, -0.18f, +0.60f), -Vector3.UnitX);
            s.RightArm.PoleDir = NormalizeSafe(Vector3.Lerp(rPoleHip, rPoleHigh, pullU), Vector3.UnitZ);

            // Off-hand grips & pulls the left-hip scabbard throat during extraction, then swings FORWARD onto pommel!
            s.PinOffHandToLiveMouth = p < 0.68f;
            s.OffHandMouthOffset = -0.05f;
            Vector3 lScabbard = mouth + pullDir * s.OffHandMouthOffset;
            float leftGuardU = Smooth01((p - 0.68f) / 0.24f);
            s.LeftArm.EndTarget = p < 0.68f
                ? lScabbard
                : Vector3.Lerp(lScabbard, guard.LeftArm.EndTarget, leftGuardU);
            Vector3 lPoleScab = NormalizeSafe(new(+0.80f, -0.44f, -0.40f), Vector3.UnitX);
            Vector3 lPoleGuard = NormalizeSafe(new(+0.46f, -0.46f, +0.76f), Vector3.UnitZ);
            s.LeftArm.PoleDir = NormalizeSafe(Vector3.Lerp(lPoleScab, lPoleGuard, leftGuardU), Vector3.UnitX);
            s.LockSupportToWeapon = p >= 0.84f;
        }
        else
        {
            // --- WESTERN / HEMA LEFT-HIP RE-SHEATHING (Ref: real_western_1.jpg) ---
            // 0.00..0.42: Left hand grips left-hip scabbard throat & braces steep diagonal; right arm lifts HIGH above right
            //             shoulder onto the exact bore ray (0.875m) so blade tip indexes straight into throat!
            // 0.42..0.94: Strict linear collinear insertion down-left along bore (0.875m -> 0.090m) until crossguard clicks home!
            // 0.94..1.00: Seated settle cleanly in front of left waist!
            float aimU = Smooth01(p / 0.42f);
            float slideU = Smooth01((p - 0.42f) / 0.52f);

            s.PelvisOffset = new Vector3(0f, -0.05f * sH, 0f);
            s.PelvisYawRad = float.Lerp(guard.PelvisYawRad, +6f * Deg, aimU);
            s.ChestYawRad = float.Lerp(guard.ChestYawRad, +8f * Deg, aimU);
            s.PelvisPitchRad = 5f * Deg;
            s.RightLeg.EndTarget = new Vector3(-hipX - 0.05f * sH, footY, -0.16f * sH);
            s.LeftLeg.EndTarget = new Vector3(+hipX + 0.05f * sH, footY, +0.22f * sH);

            var (mouth, pullDir) = ComputeScabbardBore(hipY, s.PelvisOffset, s.PelvisYawRad, s.PelvisPitchRad, in ctrl);
            Vector3 rClear = mouth + pullDir * TipClearDist;
            Vector3 rHilt = mouth + pullDir * GuardFlushDist;

            if (p < 0.42f)
            {
                s.PinBladeToLiveBore = false;
                s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, rClear, aimU);
                s.BladeDir = NormalizeSafe(Vector3.Lerp(guard.BladeDir, -pullDir, aimU), -pullDir);
                s.EdgeNormal = Vector3.UnitY;
            }
            else
            {
                s.PinBladeToLiveBore = true;
                s.LiveBoreDistance = float.Lerp(TipClearDist, GuardFlushDist, slideU);
                s.RightArm.EndTarget = Vector3.Lerp(rClear, rHilt, slideU);
                s.BladeDir = -pullDir;
                s.EdgeNormal = Vector3.UnitY;
            }

            Vector3 rPoleHigh = NormalizeSafe(new(-0.78f, -0.18f, +0.60f), -Vector3.UnitX);
            Vector3 rPoleHip = NormalizeSafe(new(-0.72f, -0.22f, +0.66f), -Vector3.UnitX);
            s.RightArm.PoleDir = NormalizeSafe(Vector3.Lerp(rPoleHigh, rPoleHip, slideU), Vector3.UnitZ);
            s.PinOffHandToLiveMouth = true;
            s.OffHandMouthOffset = -0.04f;
            s.LeftArm.EndTarget = mouth + pullDir * s.OffHandMouthOffset;
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.80f, -0.44f, -0.40f), Vector3.UnitX);
        }

        // Gaze discipline: Iaido maintains forward Zanshin eyes UP (real_iaido_1..4.jpg);
        // Western sheathing glances briefly down-left to visually index the tip into the throat!
        float ty = s.PelvisYawRad + s.ChestYawRad;
        if (!isIaido && isStow)
        {
            float glance = Pulse(p, 0.15f, 0.48f, 0.85f);
            s.NeckYawRad = -ty * 0.40f + 10f * Deg * glance;
            s.HeadYawRad = -ty * 0.30f + 12f * Deg * glance;
            s.NeckPitchRad = 10f * Deg * glance;
            s.HeadPitchRad = 12f * Deg * glance;
        }
        else
        {
            s.NeckYawRad = -ty * 0.55f;
            s.HeadYawRad = -ty * 0.45f;
        }

        s.RightHandCurl = 0.90f;
        s.LeftHandCurl = 0.78f;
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

            case CombatTechniqueKind.NamelessHaymaker:
            case CombatTechniqueKind.OverhandRight:
                // Ducking looping overhand right bomb: slip head left & drop hips while throwing wide arcing right over opponent's guard!
                s.PelvisOffset = new Vector3(+0.12f * hipDrive * sH, -0.18f * hipDrive * sH, +0.12f * hipDrive * sH);
                s.PelvisYawRad = float.Lerp(-38f * Deg, +40f * Deg, hipDrive);
                s.PelvisRollRad = +18f * Deg * hipDrive; // Slip head off centerline to the left!
                s.PelvisPitchRad = 18f * Deg * hipDrive;
                s.ChestYawRad = +24f * Deg * hipDrive;
                s.RightLeg.AnklePitchRad = 32f * Deg * hipDrive;
                s.RightArm.EndTarget = QuadBezier(
                    new Vector3(-0.38f * sH, 1.38f * sH, 0.24f * sH),
                    new Vector3(-0.22f * sH, 1.62f * sH, 0.68f * sH),
                    new Vector3(+0.06f * sH, 1.36f * sH, 0.96f * sH),
                    Smooth01((p - 0.14f) / 0.46f));
                s.RightArm.PoleDir = NormalizeSafe(new(-0.84f, +0.40f, +0.36f), -Vector3.UnitX);
                s.LeftArm.EndTarget = new Vector3(+0.20f * sH, 1.36f * sH, 0.42f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.48f, -0.82f, +0.30f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.BodyHook:
                // Deep dipping left liver hook: drop level under punches and dig upward-inward into opponent's floating ribs!
                s.PelvisOffset = new Vector3(+0.08f * hipDrive * sH, -0.22f * hipDrive * sH, +0.10f * hipDrive * sH);
                s.PelvisYawRad = float.Lerp(-12f * Deg, -46f * Deg, hipDrive);
                s.PelvisRollRad = -14f * Deg * hipDrive;
                s.ChestYawRad = -24f * Deg * hipDrive;
                s.LeftArm.EndTarget = QuadBezier(
                    new Vector3(+0.38f * sH, 0.98f * sH, 0.34f * sH),
                    new Vector3(+0.22f * sH, 1.08f * sH, 0.72f * sH),
                    new Vector3(-0.10f * sH, 1.18f * sH, 0.76f * sH),
                    Smooth01((p - 0.14f) / 0.46f));
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.78f, -0.52f, +0.34f), Vector3.UnitX);
                s.RightArm.EndTarget = new Vector3(-0.14f * sH, 1.34f * sH, 0.40f * sH);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.48f, -0.82f, +0.30f), -Vector3.UnitY);
                break;

            case CombatTechniqueKind.SpinningBackfist:
            case CombatTechniqueKind.SpinningElbow:
            {
                // Explosive 360-deg rotational spin strike (feet rotate cleanly with pelvis so legs NEVER cross!)
                float spinU = Smooth01((p - 0.10f) / 0.62f);
                float spinYaw = 360f * Deg * spinU;
                s.PelvisOffset = new Vector3(0f, -0.10f * sH, +0.12f * snap * sH);
                s.PelvisYawRad = spinYaw;
                s.ChestYawRad = 22f * Deg * snap;
                SetRotatedStanceFeet(ref s, spinYaw, hipX + 0.08f * sH, footY, +0.18f * sH, -0.16f * sH);
                bool isElbow = input.Technique == CombatTechniqueKind.SpinningElbow;
                Vector3 localHand = isElbow ? new Vector3(+0.18f * sH, 1.44f * sH, 0.56f * sH) : new Vector3(-0.08f * sH, 1.48f * sH, 0.96f * sH);
                s.RightArm.EndTarget = Vector3.Lerp(RotateY(guard.RightArm.EndTarget, spinYaw), localHand, snap);
                s.RightArm.PoleDir = isElbow
                    ? NormalizeSafe(new(-0.42f, +0.26f, +0.86f), Vector3.UnitZ)
                    : NormalizeSafe(new(-0.74f, +0.18f, +0.64f), -Vector3.UnitX);
                s.LeftArm.EndTarget = RotateY(new Vector3(+0.16f * sH, 1.42f * sH, 0.36f * sH), spinYaw);
                s.LeftArm.PoleDir = RotateY(NormalizeSafe(new(+0.50f, -0.80f, +0.32f), Vector3.UnitX), spinYaw);
                break;
            }

            case CombatTechniqueKind.FlyingKnee:
                // Explosive airborne leaping knee strike: full vertical launch driving right knee straight to opponent's chin!
                float airArc = Pulse(p, 0.14f, 0.50f, 0.88f);
                s.PelvisOffset = new Vector3(0f, (-0.14f * (1f - airArc) + 0.42f * airArc) * sH, +0.22f * airArc * sH);
                s.PelvisPitchRad = -14f * Deg * airArc;
                s.LeftFootGrounded = airArc < 0.08f;
                s.RightFootGrounded = airArc < 0.08f;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.04f * sH, footY + 0.38f * airArc * sH, -0.26f * airArc * sH);
                s.LeftLeg.AnklePitchRad = 45f * Deg * airArc;
                s.RightLeg.EndTarget = Vector3.Lerp(guard.RightLeg.EndTarget, new Vector3(-0.04f * sH, 1.32f * sH, 0.32f * sH), airArc);
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.04f, +0.46f, +0.88f), Vector3.UnitZ);
                s.RightLeg.AnklePitchRad = 52f * Deg * airArc;
                s.LeftArm.EndTarget = new Vector3(+0.22f * sH, 1.64f * sH, 0.56f * sH);
                s.RightArm.EndTarget = new Vector3(-0.34f * sH, 1.36f * sH, -0.06f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.55f, -0.75f, +0.36f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.82f, -0.45f, -0.35f), -Vector3.UnitX);
                break;

            case CombatTechniqueKind.LowCalfKick:
                // Chopping Muay Thai / MMA low shin kick slicing horizontally across opponent's lead calf/thigh!
                s.PelvisOffset = new Vector3(+0.10f * snap * sH, -0.06f * sH, +0.06f * snap * sH);
                s.PelvisYawRad = float.Lerp(-16f * Deg, +56f * Deg, hipDrive);
                s.PelvisRollRad = -10f * Deg * snap;
                s.ChestYawRad = +14f * Deg * hipDrive;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.04f * sH, footY, +0.06f * sH);
                s.RightFootGrounded = false;
                s.RightLeg.EndTarget = QuadBezier(
                    new Vector3(-0.46f * sH, 0.36f * sH, +0.12f * sH),
                    new Vector3(-0.24f * sH, 0.44f * sH, +0.62f * sH),
                    new Vector3(+0.18f * sH, 0.46f * sH, +0.86f * sH),
                    Smooth01((p - 0.14f) / 0.46f));
                // Front of knee/shin/toes points INWARD toward midline (+X) so shin strikes cleanly across!
                s.RightLeg.PoleDir = NormalizeSafe(new(+0.82f, +0.26f, +0.51f), Vector3.UnitX);
                s.RightLeg.AnklePitchRad = 48f * Deg * snap;
                s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, new Vector3(-0.48f * sH, 1.06f * sH, -0.14f * sH), snap);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.86f, -0.44f, -0.24f), -Vector3.UnitX);
                s.LeftArm.EndTarget = new Vector3(+0.16f * sH, 1.46f * sH, 0.46f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.50f, -0.80f, +0.32f), Vector3.UnitX);
                break;

            case CombatTechniqueKind.SpinningBackKick:
            {
                // Rotational rear horse/back thrust kick: spin 165 deg looking over right shoulder, drive right heel straight into opponent's solar plexus (+Z)!
                float spinW = Pulse(p, 0.08f, 0.52f, 0.96f);
                float kickYaw = 162f * Deg * spinW;
                s.PelvisOffset = new Vector3(+0.08f * spinW * sH, -0.06f * sH, -0.06f * spinW * sH);
                s.PelvisYawRad = kickYaw;
                s.PelvisPitchRad = 24f * Deg * spinW; // Counter-lean torso away (toward -Z in rotated frame = forward in rotated frame!)
                s.SpinePitchRad = 10f * Deg * spinW;
                s.ChestYawRad = -24f * Deg * spinW;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.06f * sH, footY, 0.00f);
                s.LeftLeg.PoleDir = RotateY(NormalizeSafe(new(+0.12f, 0.25f, 0.96f), Vector3.UnitZ), kickYaw);
                s.RightFootGrounded = false;
                Vector3 bkChamber = new(-0.10f * sH, 0.72f * sH, 0.14f * sH);
                Vector3 bkThrust  = new(-0.04f * sH, 1.06f * sH, 0.96f * sH); // Laser-straight rear heel thrust (+Z)!
                s.RightLeg.EndTarget = Vector3.Lerp(guard.RightLeg.EndTarget, Vector3.Lerp(bkChamber, bkThrust, snap), spinW);
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.16f, -0.78f, +0.60f), -Vector3.UnitY); // Knee pointing down for true straight back kick!
                s.RightLeg.AnklePitchRad = -22f * Deg * snap; // Heel flexed straight back into target!
                s.LeftArm.EndTarget = RotateY(new Vector3(+0.22f * sH, 1.38f * sH, 0.34f * sH), kickYaw);
                s.RightArm.EndTarget = RotateY(new Vector3(-0.26f * sH, 1.36f * sH, 0.30f * sH), kickYaw);
                s.LeftArm.PoleDir = RotateY(NormalizeSafe(new(+0.62f, -0.72f, +0.30f), Vector3.UnitX), kickYaw);
                s.RightArm.PoleDir = RotateY(NormalizeSafe(new(-0.62f, -0.72f, +0.30f), -Vector3.UnitX), kickYaw);
                break;
            }

            case CombatTechniqueKind.RoundhouseKick:
            {
                // Muay Thai High Shin Roundhouse Kick (ref_roundhouse.jpg):
                // Balance pelvis directly over left standing foot, pivot hips +78 deg open, counter-lean upper torso LEFT AWAY
                // (-Z roll rotates +Y toward +X left!) so torso & kicking leg form ONE straight athletic line across target height!
                float kickEnv = Pulse(p, 0.06f, 0.52f, 0.96f);
                float extU = Smooth01((p - 0.24f) / 0.28f) * (1f - Smooth01((p - 0.64f) / 0.30f));
                s.PelvisOffset = new Vector3(+0.14f * kickEnv * sH, -0.02f * sH, 0.00f);
                s.PelvisYawRad = float.Lerp(-14f * Deg, +78f * Deg, kickEnv);
                s.PelvisPitchRad = -6f * Deg * kickEnv;
                s.PelvisRollRad = -24f * Deg * kickEnv; // Negative Z-roll tilts +Y torso LEFT (+X), AWAY from kicking right leg!
                s.SpinePitchRad = -3f * Deg * kickEnv;
                s.ChestPitchRad = 0f;
                s.ChestYawRad = +8f * Deg * kickEnv;
                s.SpineRollRad = -10f * Deg * kickEnv;
                s.NeckPitchRad = +6f * Deg * kickEnv;
                s.HeadPitchRad = +4f * Deg * kickEnv;

                // Standing left pillar straight under shifted left hip, pivoted open!
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.08f * sH, footY, 0.00f);
                s.LeftLeg.PoleDir = NormalizeSafe(new(+0.82f, +0.20f, +0.54f), Vector3.UnitX);
                s.LeftLeg.AnklePitchRad = 16f * Deg * kickEnv;

                // Kicking right leg: chamber knee aiming toward midline -> FULL straight horizontal baseball-bat shin extension!
                // CRITICAL: Front of knee, shin edge, and plantarflexed toes point INWARD TOWARD THE MIDLINE (+X, slightly up)!
                s.RightFootGrounded = false;
                Vector3 hipR = new(s.PelvisOffset.X - hipX * MathF.Cos(s.PelvisYawRad), hipY + s.PelvisOffset.Y, s.PelvisOffset.Z + hipX * MathF.Sin(s.PelvisYawRad));
                Vector3 kickDir = NormalizeSafe(new Vector3(+0.12f, +0.40f, +0.91f), Vector3.UnitZ);
                Vector3 rhChamber = hipR + NormalizeSafe(new Vector3(-0.42f, +0.22f, +0.88f), Vector3.UnitZ) * (legLen * 0.62f);
                Vector3 rhImpact  = hipR + kickDir * (legLen * 0.98f); // Straight extended shin whip crossing into midline!
                s.RightLeg.EndTarget = extU > 0.01f
                    ? Vector3.Lerp(rhChamber, rhImpact, extU)
                    : Vector3.Lerp(guard.RightLeg.EndTarget, rhChamber, kickEnv);
                // Knee pole points INWARD toward midline (+X) & slightly up so shin/instep/toes face the midline/target (never inverted outward)!
                s.RightLeg.PoleDir = NormalizeSafe(new(+0.86f, +0.36f, +0.36f), Vector3.UnitX);
                s.RightLeg.AnklePitchRad = 58f * Deg * kickEnv; // Local-axis plantarflexion pointing toes cleanly toward midline!

                // Iconic Muay Thai right-arm straight counterweight whip outward-downward; left hand guarding jaw cleanly!
                s.RightArm.EndTarget = Vector3.Lerp(guard.RightArm.EndTarget, new Vector3(-0.56f * sH, 1.04f * sH, -0.18f * sH), kickEnv);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.92f, -0.34f, -0.18f), -Vector3.UnitX);
                s.LeftArm.EndTarget = new Vector3(+0.26f * sH, 1.44f * sH, 0.44f * sH);
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.62f, -0.72f, +0.30f), Vector3.UnitX);
                s.LeftHandCurl = 0.28f; s.RightHandCurl = 0.25f;
                break;
            }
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
            {
                // Judo O-Goshi (ref_ogoshi.jpg):
                // 0.00..0.44 Tsukuri (pivot 152 deg turning back into opponent's belly, drop hips DEEP below CoM, right arm wraps waist!)
                // 0.44..0.82 Kake (explosive leg extension hoisting opponent over hip fulcrum while pulling sleeve diagonally forward-down!)
                float entryU = Smooth01(p / 0.42f);
                float hoistU = Smooth01((p - 0.42f) / 0.38f);
                float hipDrop = float.Lerp(-0.34f, -0.10f, hoistU) * entryU * sH;
                float yaw = 152f * Deg * entryU;
                s.PelvisOffset = new Vector3(0f, hipDrop, 0.08f * entryU * sH);
                s.PelvisYawRad = yaw;
                s.PelvisPitchRad = float.Lerp(16f * Deg, 36f * Deg, hoistU) * entryU;
                s.SpinePitchRad = (10f + 12f * hoistU) * Deg;
                s.ChestPitchRad = 6f * Deg;
                s.ChestYawRad = 18f * Deg * hoistU;
                // Rotate BOTH wide squat feet AND knee poles strictly with PelvisYawRad so left/right legs NEVER cross or clip!
                SetRotatedStanceFeet(ref s, yaw, hipX + 0.13f * sH, footY, +0.06f * sH, -0.04f * sH);
                // In rotated frame (chest faces -Z, opponent behind tori's back at +Z):
                // Right arm wraps around opponent's waist (+Z side); left arm pulls sleeve downward-across in front of tori's chest (-Z)!
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.18f * sH, 1.18f * sH, +0.58f * sH), new Vector3(+0.18f * sH, 0.98f * sH, +0.34f * sH), entryU);
                s.RightArm.PoleDir = RotateY(NormalizeSafe(new(-0.72f, -0.52f, -0.45f), -Vector3.UnitX), yaw);
                s.LeftArm.EndTarget = Vector3.Lerp(new Vector3(+0.22f * sH, 1.24f * sH, +0.52f * sH), new Vector3(-0.24f * sH, 0.94f * sH, -0.48f * sH), MathF.Max(entryU * 0.65f, hoistU));
                s.LeftArm.PoleDir = RotateY(NormalizeSafe(new(+0.62f, -0.60f, +0.50f), Vector3.UnitX), yaw);
                s.LeftHandCurl = 0.88f; s.RightHandCurl = 0.85f;
                break;
            }

            case CombatTechniqueKind.ShoulderThrowSeoiNage:
            {
                // Judo Ippon Seoi Nage: ultra-deep drop squat (back turned 160 deg) clamping opponent's arm tightly over right shoulder!
                float entryU = Smooth01(p / 0.42f);
                float hoistU = Smooth01((p - 0.42f) / 0.38f);
                float yaw = 160f * Deg * entryU;
                s.PelvisOffset = new Vector3(0f, float.Lerp(-0.42f, -0.14f, hoistU) * entryU * sH, 0.10f * entryU * sH);
                s.PelvisYawRad = yaw;
                s.PelvisPitchRad = float.Lerp(20f * Deg, 46f * Deg, hoistU) * entryU;
                s.SpinePitchRad = (14f + 16f * hoistU) * Deg;
                SetRotatedStanceFeet(ref s, yaw, hipX + 0.14f * sH, footY, +0.08f * sH, -0.06f * sH);
                // Both hands pull tightly downward in front of tori's rotated chest (-Z) clamping opponent's shoulder over tori's back!
                s.RightArm.EndTarget = RotateY(new Vector3(-0.14f * sH, 1.12f * sH, +0.44f * sH), yaw);
                s.LeftArm.EndTarget  = RotateY(new Vector3(+0.10f * sH, 1.04f * sH, +0.48f * sH), yaw);
                s.RightArm.PoleDir = RotateY(NormalizeSafe(new(-0.62f, -0.66f, +0.42f), -Vector3.UnitX), yaw);
                s.LeftArm.PoleDir  = RotateY(NormalizeSafe(new(+0.62f, -0.66f, +0.42f), Vector3.UnitX), yaw);
                s.LeftHandCurl = 0.92f; s.RightHandCurl = 0.92f;
                break;
            }

            case CombatTechniqueKind.OsotoGari:
            {
                // Judo Osoto-Gari (Major Outer Reap): deep step past opponent's hip, swing right leg high forward then reap sharply backward (-Z)!
                float liftU = Pulse(p, 0.08f, 0.36f, 0.56f);
                float reapU = Smooth01((p - 0.36f) / 0.42f);
                s.PelvisOffset = new Vector3(+0.10f * sH, -0.08f * sH, +0.16f * reapU * sH);
                s.PelvisPitchRad = float.Lerp(-8f * Deg, +28f * Deg, reapU);
                s.SpinePitchRad = 12f * Deg * reapU;
                s.PelvisYawRad = -14f * Deg + 22f * Deg * reapU;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.08f * sH, footY, +0.20f * sH);
                s.RightFootGrounded = false;
                Vector3 osotoUp   = new(-0.18f * sH, 0.62f * sH, +0.62f * sH);
                Vector3 osotoReap = new(-0.18f * sH, 0.52f * sH, -0.58f * sH); // Powerful backward reap sweeping uke's leg out!
                s.RightLeg.EndTarget = p < 0.36f
                    ? Vector3.Lerp(new Vector3(-hipX - 0.08f * sH, footY, -0.20f * sH), osotoUp, liftU)
                    : Vector3.Lerp(osotoUp, osotoReap, reapU);
                s.RightLeg.PoleDir = NormalizeSafe(new(-0.22f, +0.22f, +0.94f), Vector3.UnitZ);
                s.RightLeg.AnklePitchRad = 42f * Deg;
                s.LeftArm.EndTarget = new Vector3(+0.20f * sH, 1.24f * sH, 0.72f * sH);
                s.RightArm.EndTarget = new Vector3(-0.14f * sH, 1.38f * sH, 0.80f * sH); // Driving opponent's collar backward-down!
                s.LeftArm.PoleDir = NormalizeSafe(new(+0.60f, -0.68f, +0.42f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.60f, -0.68f, +0.42f), -Vector3.UnitX);
                s.LeftHandCurl = 0.85f; s.RightHandCurl = 0.85f;
                break;
            }

            case CombatTechniqueKind.DoubleLegTakedown:
            {
                // Freestyle Wrestling Double-Leg Shoot: deep penetration step dropping front knee close to deck, chest driving forward, arms scooping behind both knees!
                float shootU = Pulse(p, 0.08f, 0.48f, 0.94f);
                s.PelvisOffset = new Vector3(0f, -0.44f * shootU * sH, +0.22f * shootU * sH);
                s.PelvisPitchRad = 32f * Deg * shootU;
                s.SpinePitchRad = 12f * Deg * shootU;
                s.NeckPitchRad = -24f * Deg * shootU; // Head UP driving into opponent's ribs (never head-down)!
                s.HeadPitchRad = -18f * Deg * shootU;
                s.LeftLeg.EndTarget = new Vector3(+hipX + 0.10f * sH, footY, +0.44f * sH);
                s.RightLeg.EndTarget = new Vector3(-hipX - 0.10f * sH, footY, -0.34f * sH);
                s.RightLeg.AnklePitchRad = 52f * Deg * shootU; // Trailing drive foot pushing off toes!
                s.LeftArm.EndTarget  = new Vector3(+0.22f * sH, 0.72f * sH, 0.86f * sH);
                s.RightArm.EndTarget = new Vector3(-0.22f * sH, 0.72f * sH, 0.86f * sH);
                s.LeftArm.PoleDir  = NormalizeSafe(new(+0.68f, -0.58f, +0.44f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.68f, -0.58f, +0.44f), -Vector3.UnitX);
                s.LeftHandCurl = 0.82f; s.RightHandCurl = 0.82f;
                break;
            }

            case CombatTechniqueKind.ArmDrag:
            {
                // 2-on-1 Cross-Body Wrestling Arm Drag: snap opponent's wrist across hip while stepping cleanly outside to their back!
                s.PelvisOffset = new Vector3(-0.14f * act * sH, -0.16f * sH, +0.10f * act * sH);
                s.PelvisYawRad = float.Lerp(-10f * Deg, +42f * Deg, act);
                s.LeftArm.EndTarget  = Vector3.Lerp(new Vector3(+0.18f * sH, 1.24f * sH, 0.74f * sH), new Vector3(+0.36f * sH, 1.06f * sH, 0.34f * sH), act);
                s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.04f * sH, 1.32f * sH, 0.78f * sH), new Vector3(+0.22f * sH, 1.22f * sH, 0.56f * sH), act);
                s.LeftArm.PoleDir  = NormalizeSafe(new(+0.72f, -0.56f, +0.40f), Vector3.UnitX);
                s.RightArm.PoleDir = NormalizeSafe(new(-0.56f, -0.70f, +0.44f), -Vector3.UnitX);
                s.LeftHandCurl = 0.88f; s.RightHandCurl = 0.88f;
                break;
            }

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

    /// <summary>Rotates a character-space vector around +Y by <paramref name="yawRad"/> (matching ComposeCharEuler Y-yaw).</summary>
    private static Vector3 RotateY(Vector3 v, float yawRad)
    {
        if (MathF.Abs(yawRad) < 1e-4f) return v;
        float c = MathF.Cos(yawRad);
        float s = MathF.Sin(yawRad);
        return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
    }

    /// <summary>
    /// Places left &amp; right stance feet and forward knee poles in the pelvis-rotated frame so high-yaw spins and
    /// throws (O-Goshi, Seoi-Nage, Spinning Backfist/Elbow) NEVER cross or clip the legs through each other!
    /// </summary>
    private static void SetRotatedStanceFeet(ref ParametricCombatSample s, float yawRad, float halfWidth, float footY, float leftLocalZ, float rightLocalZ)
    {
        Vector3 lLocal = new(+halfWidth, footY, leftLocalZ);
        Vector3 rLocal = new(-halfWidth, footY, rightLocalZ);
        Vector3 lRot = RotateY(lLocal, yawRad);
        Vector3 rRot = RotateY(rLocal, yawRad);
        s.LeftLeg.EndTarget = new Vector3(s.PelvisOffset.X + lRot.X, footY, s.PelvisOffset.Z + lRot.Z);
        s.RightLeg.EndTarget = new Vector3(s.PelvisOffset.X + rRot.X, footY, s.PelvisOffset.Z + rRot.Z);
        s.LeftLeg.PoleDir = RotateY(NormalizeSafe(new Vector3(+0.22f, 0.20f, 0.95f), Vector3.UnitZ), yawRad);
        s.RightLeg.PoleDir = RotateY(NormalizeSafe(new Vector3(-0.22f, 0.20f, 0.95f), Vector3.UnitZ), yawRad);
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

using System.Numerics;
using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Animation;

/// <summary>Input frame for <see cref="ParametricWeaponHandlingModel.Evaluate"/> (character-local: +X left, +Y up, +Z forward).</summary>
public struct ParametricWeaponHandlingInput
{
    public WeaponCarryPosture Posture;
    public WeaponHandlingAction Action;
    /// <summary>0..1 normalized progress through <see cref="Action"/>.</summary>
    public float ActionPhase;
    /// <summary>Vertical aim pitch in radians (+ pitches muzzle UP, - pitches muzzle DOWN).</summary>
    public float AimPitchRad;
    /// <summary>Weapon geometry (grip, support hand, sights, buttstock, front/rear sling swivels).</summary>
    public WeaponHandlingGeometry Geometry;
    public bool HasSling;
    public bool Mirror;

    // Live rig measurements (character-local metres)
    public float HipY;
    public float HipX;
    public float FootY;
    public float ShoulderY;
    public float EyeY;
    public float ShoulderHalfWidth;
    public float ArmLength;
    public float LegLength;
}

/// <summary>Full-body + weapon + sling output sample in character-local space.</summary>
public struct ParametricWeaponHandlingSample
{
    public bool Active;
    public bool DriveLegs;

    public Vector3 PelvisOffset;
    public float PelvisPitchRad, PelvisYawRad, PelvisRollRad;
    public float SpinePitchRad, SpineYawRad, SpineRollRad;
    public float ChestPitchRad, ChestYawRad, ChestRollRad;
    public float NeckPitchRad, NeckYawRad, NeckRollRad;
    public float HeadPitchRad, HeadYawRad, HeadRollRad;

    public ParametricCombatLimb LeftLeg;
    public ParametricCombatLimb RightLeg;
    public ParametricCombatLimb LeftArm;
    public ParametricCombatLimb RightArm;

    public bool RightHandOnWeapon;
    public bool LeftHandOnWeapon;
    public float LeftHandCurl;
    public float RightHandCurl;

    /// <summary>Solved weapon root position and rotation in character-local space (+Z muzzle, +Y up).</summary>
    public Vector3 WeaponPosChar;
    public Quaternion WeaponRotChar;

    /// <summary>Sling routing topology, loop-throw opening factor, and quick-adjust slack (m).</summary>
    public WeaponSlingTopology SlingTopology;
    public float SlingLoopOpen;
    public float SlingSlack;
}

/// <summary>
/// Pure-math, zero-keyframe generic weapon handling, aiming, carrying, and 2-point slinging biomechanical model.
/// Derived from US Army FM/TC 3-22.9 marksmanship doctrine and modern 2-point tactical sling swim-through / loop-throw mechanics.
/// Works generically for any firearm or long weapon via <see cref="WeaponHandlingGeometry"/>.
/// </summary>
public static class ParametricWeaponHandlingModel
{
    private const float Deg = MathF.PI / 180f;

    public static ParametricWeaponHandlingSample Evaluate(in ParametricWeaponHandlingInput input)
    {
        if (input.Posture == WeaponCarryPosture.None && input.Action == WeaponHandlingAction.None)
            return default;

        float hipY = input.HipY > 0.3f ? input.HipY : 0.96f;
        float hipX = input.HipX > 0.03f ? input.HipX : 0.105f;
        float footY = input.FootY > 0.01f ? input.FootY : 0.12f;
        float sH = hipY / 0.96f;
        // Anchor upper-body weapon height directly to measured shoulder & eye heights so ADS sights hit EYE LEVEL on every rig!
        float shY = input.ShoulderY > 0.8f ? input.ShoulderY : hipY + 0.54f * sH;
        float eyeY = input.EyeY > 1.0f ? input.EyeY : shY + 0.22f * sH;
        var geom = input.Geometry.IsTwoHanded || input.Geometry.MuzzleLocal.LengthSquared() > 1e-4f
            ? input.Geometry
            : WeaponHandlingGeometry.M16Default;

        // Without a mounted RifleSling attachment, sling-donning/stowing actions and hands-free sling postures fall back cleanly
        // to held RelaxedCarry so an unslinged rifle never floats unsupported in mid-air!
        WeaponCarryPosture effPosture = input.Posture;
        WeaponHandlingAction effAction = input.Action;
        if (!input.HasSling)
        {
            if (effAction is WeaponHandlingAction.DonSlingLoopThrow or WeaponHandlingAction.SwimToBackSling
                or WeaponHandlingAction.PresentFromSling or WeaponHandlingAction.DoffSlingOverhead)
                effAction = WeaponHandlingAction.None;
            if (effPosture is WeaponCarryPosture.PatrolSlingHang or WeaponCarryPosture.BackSlingCarry or WeaponCarryPosture.ShoulderSlingCarry)
                effPosture = WeaponCarryPosture.RelaxedCarry;
        }

        ParametricWeaponHandlingSample s;
        if (effAction != WeaponHandlingAction.None)
        {
            s = effAction switch
            {
                WeaponHandlingAction.DonSlingLoopThrow => EvaluateDonSlingLoopThrow(in input, geom, hipY, hipX, footY, shY, eyeY, sH),
                WeaponHandlingAction.SwimToBackSling => EvaluateSwimToBackSling(in input, geom, hipY, hipX, footY, shY, eyeY, sH),
                WeaponHandlingAction.PresentFromSling => EvaluatePresentFromSling(in input, geom, hipY, hipX, footY, shY, eyeY, sH),
                WeaponHandlingAction.DoffSlingOverhead => EvaluateDoffSlingOverhead(in input, geom, hipY, hipX, footY, shY, eyeY, sH),
                _ => EvaluatePosture(effPosture, input.AimPitchRad, input.HasSling, geom, hipY, hipX, footY, shY, eyeY, sH),
            };
        }
        else
        {
            s = EvaluatePosture(effPosture, input.AimPitchRad, input.HasSling, geom, hipY, hipX, footY, shY, eyeY, sH);
        }

        // Compute exact hand targets from weapon sockets whenever a hand is actively holding the weapon!
        if (s.RightHandOnWeapon)
            s.RightArm.EndTarget = s.WeaponPosChar + Vector3.Transform(geom.GripLocal, s.WeaponRotChar);
        if (s.LeftHandOnWeapon && geom.IsTwoHanded)
            s.LeftArm.EndTarget = s.WeaponPosChar + Vector3.Transform(geom.SupportHandLocal, s.WeaponRotChar);

        if (input.Mirror)
            MirrorSample(ref s);

        return s;
    }

    // =========================================================================================================
    // 1. STATIC & AIMING CARRY POSTURES (FM 3-22.9 ADS / Low Ready / High Ready / Hipfire / Patrol / Back / Shoulder)
    // =========================================================================================================

    private static ParametricWeaponHandlingSample EvaluatePosture(
        WeaponCarryPosture posture, float aimPitchRad, bool hasSling,
        in WeaponHandlingGeometry geom, float hipY, float hipX, float footY, float shY, float eyeY, float sH)
    {
        float pitchClamp = Math.Clamp(aimPitchRad, -55f * Deg, 55f * Deg);
        var s = CreateAthleticStance(hipY, hipX, footY, sH, wideReady: posture is WeaponCarryPosture.Ads or WeaponCarryPosture.LowReady or WeaponCarryPosture.HighReady or WeaponCarryPosture.Hipfire);

        switch (posture)
        {
            case WeaponCarryPosture.Ads:
                {
                    // Textbook FM 3-22.9 / UF-PRO ADS:
                    // - Athletic squared-forward stance with slight forward recoil lean (+8 deg)
                    // - Buttstock seated HIGH & FIRM in right pectoral-deltoid SHOULDER POCKET so Sight aligns DEAD-LEVEL with EyeY!
                    // - Subtle cheek weld onto stock comb (gentle neck forward + slight right roll)
                    // - Firing elbow tucked cleanly downward ~36 deg (zero chicken-wing!)
                    float drop = -0.045f * sH;
                    s.PelvisOffset = new Vector3(0f, drop, 0.02f * sH);
                    s.PelvisYawRad = -14f * Deg;
                    s.ChestYawRad = -8f * Deg;
                    s.PelvisPitchRad = 7f * Deg;
                    s.SpinePitchRad = 3f * Deg - pitchClamp * 0.25f;
                    s.ChestPitchRad = 2f * Deg - pitchClamp * 0.35f;

                    s.NeckYawRad = +12f * Deg;
                    s.HeadYawRad = +10f * Deg;
                    s.NeckPitchRad = +8f * Deg - pitchClamp * 0.20f;
                    s.HeadPitchRad = +4f * Deg - pitchClamp * 0.20f;
                    s.HeadRollRad = -8f * Deg; // Cheek drops cleanly onto stock comb!

                    // Align weapon vertically so Sight sits directly at live eye height while buttplate seats FLUSH
                    // on the anterior surface of the forward-leaning pectoral-deltoid shoulder pocket (ZERO torso clipping!).
                    float targetSightY = MathF.Max(shY + drop + 0.11f, (eyeY + drop) - 0.06f);
                    float buttTargetY = targetSightY - (geom.SightLocal.Y - geom.ButtstockLocal.Y);
                    Vector3 pocket = new(-0.122f * sH, buttTargetY, 0.245f * sH);
                    Quaternion wRot = WeaponEuler(-pitchClamp, 0f, 0f);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = pocket - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = true;
                    s.LeftHandOnWeapon = geom.IsTwoHanded;
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.48f, -0.86f, -0.18f), -Vector3.UnitY); // Tucked firing elbow!
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.42f, -0.89f, +0.16f), -Vector3.UnitY);  // Clean under-handguard support elbow!
                    s.RightHandCurl = 0.88f;
                    s.LeftHandCurl = 0.84f;
                    s.SlingTopology = hasSling ? WeaponSlingTopology.CrossBodyFront : WeaponSlingTopology.FreeHanging;
                    s.SlingSlack = 0.14f;
                    break;
                }

            case WeaponCarryPosture.LowReady:
                {
                    // FM 3-22.9 Low Ready: buttstock stays anchored high in shoulder pocket, muzzle depressed ~32 deg down!
                    float drop = -0.035f * sH;
                    s.PelvisOffset = new Vector3(0f, drop, 0.01f * sH);
                    s.PelvisYawRad = -12f * Deg;
                    s.ChestYawRad = -6f * Deg;
                    s.PelvisPitchRad = 5f * Deg;
                    s.SpinePitchRad = 2f * Deg;
                    s.NeckYawRad = +10f * Deg;
                    s.HeadYawRad = +8f * Deg;
                    s.HeadPitchRad = 0f;

                    Vector3 pocket = new(-0.130f * sH, shY + drop + 0.01f, 0.240f * sH);
                    Quaternion wRot = WeaponEuler(+32f * Deg, +6f * Deg, -4f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = pocket - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = true;
                    s.LeftHandOnWeapon = geom.IsTwoHanded;
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.56f, -0.80f, -0.22f), -Vector3.UnitY);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.52f, -0.82f, +0.20f), -Vector3.UnitY);
                    s.RightHandCurl = 0.85f;
                    s.LeftHandCurl = 0.80f;
                    s.SlingTopology = hasSling ? WeaponSlingTopology.CrossBodyFront : WeaponSlingTopology.FreeHanging;
                    s.SlingSlack = 0.12f;
                    break;
                }

            case WeaponCarryPosture.HighReady:
                {
                    // CQB Compressed High Ready (matching safariland_carry_0.jpg):
                    float drop = -0.04f * sH;
                    s.PelvisOffset = new Vector3(0f, drop, 0.02f * sH);
                    s.PelvisYawRad = -14f * Deg;
                    s.ChestYawRad = -6f * Deg;
                    s.PelvisPitchRad = 6f * Deg;
                    s.NeckYawRad = +11f * Deg;
                    s.HeadYawRad = +9f * Deg;

                    Vector3 ribIndex = new(-0.150f * sH, shY + drop - 0.13f, 0.255f * sH);
                    Quaternion wRot = WeaponEuler(-38f * Deg, +12f * Deg, -6f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = ribIndex - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = true;
                    s.LeftHandOnWeapon = geom.IsTwoHanded;
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.46f, -0.87f, -0.16f), -Vector3.UnitY);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.46f, -0.87f, +0.16f), -Vector3.UnitY);
                    s.RightHandCurl = 0.88f;
                    s.LeftHandCurl = 0.84f;
                    s.SlingTopology = hasSling ? WeaponSlingTopology.CrossBodyFront : WeaponSlingTopology.FreeHanging;
                    s.SlingSlack = 0.12f;
                    break;
                }

            case WeaponCarryPosture.Hipfire:
                {
                    float drop = -0.04f * sH;
                    s.PelvisOffset = new Vector3(0f, drop, 0.02f * sH);
                    s.PelvisYawRad = -16f * Deg;
                    s.ChestYawRad = -8f * Deg;
                    s.PelvisPitchRad = 6f * Deg;
                    s.NeckYawRad = +13f * Deg;
                    s.HeadYawRad = +11f * Deg;

                    Vector3 hipIndex = new(-0.178f * sH, shY + drop - 0.18f, 0.245f * sH);
                    Quaternion wRot = WeaponEuler(-pitchClamp * 0.7f, +3f * Deg, -10f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = hipIndex - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = true;
                    s.LeftHandOnWeapon = geom.IsTwoHanded;
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.60f, -0.76f, -0.26f), -Vector3.UnitY);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.54f, -0.82f, +0.20f), -Vector3.UnitY);
                    s.RightHandCurl = 0.86f;
                    s.LeftHandCurl = 0.80f;
                    s.SlingTopology = hasSling ? WeaponSlingTopology.CrossBodyFront : WeaponSlingTopology.FreeHanging;
                    s.SlingSlack = 0.14f;
                    break;
                }

            case WeaponCarryPosture.PatrolSlingHang:
                {
                    // Hands-Free 2-Point Cross-Body Front Patrol Hang (matching step_1, step_2, step_4!):
                    // Buttstock HIGH on right pectoral (right below collarbone!), muzzle angled down-left across front hips!
                    s.PelvisOffset = new Vector3(0f, -0.015f * sH, 0f);
                    s.PelvisYawRad = 0f;
                    s.ChestYawRad = 0f;

                    Vector3 chestStock = new(-0.108f * sH, shY - 0.04f, 0.230f * sH);
                    Quaternion wRot = WeaponEuler(+60f * Deg, +26f * Deg, +78f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = chestStock - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = false;
                    s.LeftHandOnWeapon = false;
                    s.RightArm.EndTarget = new Vector3(-0.27f * sH, hipY + 0.00f, +0.06f * sH);
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.82f, -0.45f, -0.35f), -Vector3.UnitX);
                    s.LeftArm.EndTarget = new Vector3(+0.27f * sH, hipY + 0.00f, +0.06f * sH);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.45f, -0.35f), Vector3.UnitX);
                    s.RightHandCurl = 0.18f;
                    s.LeftHandCurl = 0.18f;
                    s.SlingTopology = WeaponSlingTopology.CrossBodyFront;
                    s.SlingSlack = 0.02f;
                    break;
                }

            case WeaponCarryPosture.BackSlingCarry:
                {
                    // Hands-Free Diagonal Back Carry (matching step_3!):
                    // Buttstock HIGH behind right shoulder blade (shY + 0.08m!), muzzle angled down-left behind left hip,
                    // 2-point strap running HIGH over right collarbone & diagonally across chest!
                    s.PelvisOffset = new Vector3(0f, -0.015f * sH, 0f);
                    s.PelvisYawRad = 0f;
                    s.ChestYawRad = 0f;

                    Vector3 backStock = new(-0.118f * sH, shY + 0.07f, -0.225f * sH);
                    Quaternion wRot = WeaponEuler(+56f * Deg, +148f * Deg, -82f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = backStock - Vector3.Transform(geom.ButtstockLocal, wRot);

                    s.RightHandOnWeapon = false;
                    s.LeftHandOnWeapon = false;
                    s.RightArm.EndTarget = new Vector3(-0.26f * sH, hipY - 0.02f, +0.04f * sH);
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.82f, -0.45f, -0.35f), -Vector3.UnitX);
                    s.LeftArm.EndTarget = new Vector3(+0.26f * sH, hipY - 0.02f, +0.04f * sH);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.45f, -0.35f), Vector3.UnitX);
                    s.RightHandCurl = 0.15f;
                    s.LeftHandCurl = 0.15f;
                    s.SlingTopology = WeaponSlingTopology.CrossBodyBack;
                    s.SlingSlack = 0.02f;
                    break;
                }

            case WeaponCarryPosture.ShoulderSlingCarry:
                {
                    // Traditional American Over-the-Right-Shoulder Carry (muzzle UP, right hand steadying the strap!)
                    s.PelvisOffset = new Vector3(0f, -0.01f * sH, 0f);
                    Vector3 shCenter = new(-0.270f * sH, shY - 0.08f, -0.135f * sH);
                    Quaternion wRot = WeaponEuler(-82f * Deg, +8f * Deg, -88f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = shCenter;

                    s.RightHandOnWeapon = false;
                    s.LeftHandOnWeapon = false;
                    s.RightArm.EndTarget = new Vector3(-0.21f * sH, shY - 0.14f, +0.17f * sH);
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.86f, -0.46f, -0.20f), -Vector3.UnitX);
                    s.LeftArm.EndTarget = new Vector3(+0.26f * sH, hipY - 0.02f, +0.04f * sH);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.45f, -0.35f), Vector3.UnitX);
                    s.RightHandCurl = 0.65f;
                    s.LeftHandCurl = 0.15f;
                    s.SlingTopology = WeaponSlingTopology.OverRightShoulder;
                    s.SlingSlack = 0.04f;
                    break;
                }

            default: // RelaxedCarry (administrative port carry across waist/lower chest)
                {
                    s.PelvisOffset = new Vector3(0f, -0.015f * sH, 0f);
                    s.PelvisYawRad = -6f * Deg;
                    s.ChestYawRad = -4f * Deg;
                    s.NeckYawRad = +6f * Deg;
                    s.HeadYawRad = +4f * Deg;

                    Vector3 carryOrigin = new(-0.08f * sH, shY - 0.30f, 0.27f * sH);
                    Quaternion wRot = WeaponEuler(+20f * Deg, +44f * Deg, +12f * Deg);
                    s.WeaponRotChar = wRot;
                    s.WeaponPosChar = carryOrigin;

                    s.RightHandOnWeapon = true;
                    s.LeftHandOnWeapon = geom.IsTwoHanded;
                    s.RightArm.PoleDir = NormalizeSafe(new(-0.76f, -0.58f, -0.28f), -Vector3.UnitX);
                    s.LeftArm.PoleDir = NormalizeSafe(new(+0.72f, -0.62f, +0.30f), Vector3.UnitX);
                    s.RightHandCurl = 0.72f;
                    s.LeftHandCurl = 0.65f;
                    s.SlingTopology = WeaponSlingTopology.FreeHanging;
                    s.SlingSlack = 0.16f;
                    break;
                }
        }

        return s;
    }

    // =========================================================================================================
    // 2. MULTI-PHASE SLINGING & HANDLING TRANSITIONS (Loop-Throw / Swim-Through Donning, Swim-to-Back, Present!)
    // =========================================================================================================

    private static ParametricWeaponHandlingSample EvaluateDonSlingLoopThrow(
        in ParametricWeaponHandlingInput input, in WeaponHandlingGeometry geom,
        float hipY, float hipX, float footY, float shY, float eyeY, float sH)
    {
        float p = Math.Clamp(input.ActionPhase, 0f, 1f);
        var start = EvaluatePosture(WeaponCarryPosture.RelaxedCarry, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);
        var patrol = EvaluatePosture(WeaponCarryPosture.PatrolSlingHang, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);

        var s = CreateAthleticStance(hipY, hipX, footY, sH, wideReady: false);

        // Key weapon poses along the loop-throw / swim-through arc:
        // K1 (0.20): Rifle held HORIZONTALLY broadside across front chest (+78 deg yaw) while support hand grabs & spreads hanging strap loop wide open!
        // K2 (0.46): Rifle lifted HIGH overhead/front while throwing open sling loop OVER the head & right shoulder & punching support arm UP through the loop (step_6)!
        // K3 (0.72): Rifle lowers diagonally across chest as strap settles high over right collarbone & behind upper back!
        // K4 (1.00): Cinched high PatrolSlingHang!
        Vector3 wPos1 = new(-0.04f * sH, shY - 0.16f, 0.44f * sH);
        Quaternion wRot1 = WeaponEuler(+4f * Deg, +78f * Deg, +8f * Deg);

        Vector3 wPos2 = new(-0.06f * sH, eyeY + 0.17f, 0.40f * sH);
        Quaternion wRot2 = WeaponEuler(-8f * Deg, +68f * Deg, +34f * Deg);

        Vector3 wPos3 = new(-0.04f * sH, shY - 0.04f, 0.30f * sH);
        Quaternion wRot3 = WeaponEuler(+42f * Deg, +34f * Deg, +68f * Deg);

        if (p < 0.24f)
        {
            float u = Smooth01(p / 0.24f);
            s.WeaponPosChar = Vector3.Lerp(start.WeaponPosChar, wPos1, u);
            s.WeaponRotChar = Quaternion.Slerp(start.WeaponRotChar, wRot1, u);
            s.RightHandOnWeapon = true;
            s.LeftHandOnWeapon = false;
            // Support hand reaches DOWN to pull & spread the hanging 2-point strap wide open into an unmistakable triangle!
            Vector3 frontSw = s.WeaponPosChar + Vector3.Transform(geom.SlingFrontLocal, s.WeaponRotChar);
            Vector3 rearSw = s.WeaponPosChar + Vector3.Transform(geom.SlingRearLocal, s.WeaponRotChar);
            Vector3 loopPull = (frontSw + rearSw) * 0.5f + new Vector3(+0.08f * sH, -0.34f * sH, +0.12f * sH);
            s.LeftArm.EndTarget = Vector3.Lerp(start.LeftArm.EndTarget, loopPull, u);
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.40f, +0.40f), Vector3.UnitX);
            s.SlingTopology = WeaponSlingTopology.OpenLoopFront;
            s.SlingLoopOpen = u;
            s.SlingSlack = 0.38f;
            s.HeadPitchRad = 8f * Deg * u;
        }
        else if (p < 0.54f)
        {
            float u = Smooth01((p - 0.24f) / 0.30f);
            s.WeaponPosChar = QuadBezier(wPos1, new Vector3(-0.08f * sH, eyeY + 0.06f, 0.44f * sH), wPos2, u);
            s.WeaponRotChar = Quaternion.Slerp(wRot1, wRot2, u);
            s.RightHandOnWeapon = true;
            s.LeftHandOnWeapon = false;

            // SWIM-THROUGH (matching step_6!): Support arm punches HIGH UP through the open sling loop while head ducks cleanly!
            Vector3 swimEnter = new(+0.16f * sH, shY - 0.08f, 0.34f * sH);
            Vector3 swimApex = new(+0.18f * sH, eyeY + 0.14f, 0.24f * sH);
            s.LeftArm.EndTarget = QuadBezier(swimEnter, new Vector3(+0.24f * sH, shY + 0.12f, 0.32f * sH), swimApex, u);
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.86f, -0.18f, +0.48f), Vector3.UnitX);

            float duckEnv = MathF.Sin(u * MathF.PI);
            s.PelvisOffset = new Vector3(0f, -0.05f * duckEnv * sH, 0f);
            s.SpinePitchRad = 6f * Deg * duckEnv;
            s.NeckPitchRad = 12f * Deg * duckEnv;
            s.HeadPitchRad = 14f * Deg * duckEnv;
            s.ChestYawRad = -10f * Deg * u;

            s.SlingTopology = WeaponSlingTopology.PassingOverHead;
            s.SlingLoopOpen = 1.0f;
            s.SlingSlack = 0.42f;
        }
        else if (p < 0.80f)
        {
            float u = Smooth01((p - 0.54f) / 0.26f);
            s.WeaponPosChar = Vector3.Lerp(wPos2, wPos3, u);
            s.WeaponRotChar = Quaternion.Slerp(wRot2, wRot3, u);
            s.RightHandOnWeapon = true;
            s.LeftHandOnWeapon = false;

            Vector3 swimApex = new(+0.18f * sH, eyeY + 0.14f, 0.24f * sH);
            Vector3 handguardNow = s.WeaponPosChar + Vector3.Transform(geom.SupportHandLocal, s.WeaponRotChar);
            s.LeftArm.EndTarget = QuadBezier(swimApex, new Vector3(+0.34f * sH, shY + 0.06f, 0.22f * sH), handguardNow, u);
            s.LeftArm.PoleDir = NormalizeSafe(new(+0.82f, -0.45f, +0.34f), Vector3.UnitX);

            s.HeadPitchRad = 10f * Deg * (1f - u);
            s.ChestYawRad = float.Lerp(-10f * Deg, 0f, u);
            s.SlingTopology = u < 0.35f ? WeaponSlingTopology.PassingOverHead : WeaponSlingTopology.CrossBodyFront;
            s.SlingLoopOpen = 1f - u;
            s.SlingSlack = float.Lerp(0.36f, 0.10f, u);
        }
        else
        {
            float u = Smooth01((p - 0.80f) / 0.20f);
            s.WeaponPosChar = Vector3.Lerp(wPos3, patrol.WeaponPosChar, u);
            s.WeaponRotChar = Quaternion.Slerp(wRot3, patrol.WeaponRotChar, u);
            s.RightHandOnWeapon = u < 0.55f;
            s.LeftHandOnWeapon = false;
            Vector3 gripNow = s.WeaponPosChar + Vector3.Transform(geom.GripLocal, s.WeaponRotChar);
            Vector3 suppNow = s.WeaponPosChar + Vector3.Transform(geom.SupportHandLocal, s.WeaponRotChar);
            if (!s.RightHandOnWeapon)
                s.RightArm.EndTarget = Vector3.Lerp(gripNow, patrol.RightArm.EndTarget, (u - 0.55f) / 0.45f);
            s.LeftArm.EndTarget = Vector3.Lerp(suppNow, patrol.LeftArm.EndTarget, u);
            s.LeftArm.PoleDir = patrol.LeftArm.PoleDir;
            s.SlingTopology = WeaponSlingTopology.CrossBodyFront;
            s.SlingLoopOpen = 0f;
            s.SlingSlack = float.Lerp(0.10f, 0.02f, u);
        }

        s.RightArm.PoleDir = NormalizeSafe(new(-0.76f, -0.52f, -0.38f), -Vector3.UnitX);
        s.RightHandCurl = s.RightHandOnWeapon ? 0.88f : 0.20f;
        s.LeftHandCurl = p < 0.85f ? 0.65f : 0.18f;
        return s;
    }

    private static ParametricWeaponHandlingSample EvaluateSwimToBackSling(
        in ParametricWeaponHandlingInput input, in WeaponHandlingGeometry geom,
        float hipY, float hipX, float footY, float shY, float eyeY, float sH)
    {
        float p = Math.Clamp(input.ActionPhase, 0f, 1f);
        var front = EvaluatePosture(WeaponCarryPosture.LowReady, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);
        var back = EvaluatePosture(WeaponCarryPosture.BackSlingCarry, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);
        var s = CreateAthleticStance(hipY, hipX, footY, sH, wideReady: false);

        Vector3 overShoulderPos = new(-0.28f * sH, shY + 0.14f, 0.06f * sH);
        Quaternion overShoulderRot = WeaponEuler(-30f * Deg, +105f * Deg, -60f * Deg);

        if (p < 0.35f)
        {
            float u = Smooth01(p / 0.35f);
            s.WeaponPosChar = Vector3.Lerp(front.WeaponPosChar, new Vector3(-0.22f * sH, shY - 0.06f, 0.24f * sH), u);
            s.WeaponRotChar = Quaternion.Slerp(front.WeaponRotChar, WeaponEuler(+10f * Deg, +55f * Deg, +25f * Deg), u);
            s.RightHandOnWeapon = true;
            s.LeftHandOnWeapon = false;
            s.LeftArm.EndTarget = Vector3.Lerp(front.LeftArm.EndTarget, new Vector3(+0.28f * sH, hipY + 0.12f, 0.14f * sH), u);
            s.SlingTopology = WeaponSlingTopology.CrossBodyFront;
            s.SlingSlack = 0.22f;
            s.ChestYawRad = -14f * Deg * u;
        }
        else if (p < 0.78f)
        {
            float u = Smooth01((p - 0.35f) / 0.43f);
            s.WeaponPosChar = QuadBezier(new Vector3(-0.22f * sH, shY - 0.06f, 0.24f * sH), overShoulderPos, back.WeaponPosChar, u);
            s.WeaponRotChar = u < 0.5f
                ? Quaternion.Slerp(WeaponEuler(+10f * Deg, +55f * Deg, +25f * Deg), overShoulderRot, u * 2f)
                : Quaternion.Slerp(overShoulderRot, back.WeaponRotChar, (u - 0.5f) * 2f);
            s.RightHandOnWeapon = u < 0.85f;
            s.LeftHandOnWeapon = false;
            if (!s.RightHandOnWeapon)
                s.RightArm.EndTarget = Vector3.Lerp(back.WeaponPosChar + Vector3.Transform(geom.GripLocal, back.WeaponRotChar), back.RightArm.EndTarget, (u - 0.85f) / 0.15f);
            s.LeftArm.EndTarget = back.LeftArm.EndTarget;
            s.SlingTopology = u < 0.45f ? WeaponSlingTopology.OverRightShoulder : WeaponSlingTopology.CrossBodyBack;
            s.SlingSlack = float.Lerp(0.22f, 0.04f, u);
            s.ChestYawRad = float.Lerp(-14f * Deg, 0f, u);
        }
        else
        {
            float u = Smooth01((p - 0.78f) / 0.22f);
            s.WeaponPosChar = back.WeaponPosChar;
            s.WeaponRotChar = back.WeaponRotChar;
            s.RightHandOnWeapon = false;
            s.LeftHandOnWeapon = false;
            s.RightArm.EndTarget = Vector3.Lerp(new Vector3(-0.28f * sH, shY - 0.18f, -0.06f * sH), back.RightArm.EndTarget, u);
            s.LeftArm.EndTarget = back.LeftArm.EndTarget;
            s.SlingTopology = WeaponSlingTopology.CrossBodyBack;
            s.SlingSlack = 0.02f;
        }

        s.RightArm.PoleDir = NormalizeSafe(new(-0.80f, -0.45f, -0.38f), -Vector3.UnitX);
        s.LeftArm.PoleDir = NormalizeSafe(new(+0.80f, -0.45f, -0.38f), Vector3.UnitX);
        s.RightHandCurl = s.RightHandOnWeapon ? 0.85f : 0.18f;
        s.LeftHandCurl = 0.18f;
        return s;
    }

    private static ParametricWeaponHandlingSample EvaluatePresentFromSling(
        in ParametricWeaponHandlingInput input, in WeaponHandlingGeometry geom,
        float hipY, float hipX, float footY, float shY, float eyeY, float sH)
    {
        float p = Math.Clamp(input.ActionPhase, 0f, 1f);
        var patrol = EvaluatePosture(WeaponCarryPosture.PatrolSlingHang, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);
        var lowReady = EvaluatePosture(WeaponCarryPosture.LowReady, 0f, true, geom, hipY, hipX, footY, shY, eyeY, sH);
        var ads = EvaluatePosture(WeaponCarryPosture.Ads, input.AimPitchRad, true, geom, hipY, hipX, footY, shY, eyeY, sH);

        return p < 0.55f
            ? BlendSamples(patrol, lowReady, Smooth01(p / 0.55f))
            : BlendSamples(lowReady, ads, Smooth01((p - 0.55f) / 0.45f));
    }

    private static ParametricWeaponHandlingSample EvaluateDoffSlingOverhead(
        in ParametricWeaponHandlingInput input, in WeaponHandlingGeometry geom,
        float hipY, float hipX, float footY, float shY, float eyeY, float sH)
    {
        var rev = input;
        rev.Action = WeaponHandlingAction.DonSlingLoopThrow;
        rev.ActionPhase = 1f - Math.Clamp(input.ActionPhase, 0f, 1f);
        return EvaluateDonSlingLoopThrow(in rev, geom, hipY, hipX, footY, shY, eyeY, sH);
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static ParametricWeaponHandlingSample CreateAthleticStance(
        float hipY, float hipX, float footY, float sH, bool wideReady)
    {
        float stanceW = hipX + (wideReady ? 0.085f : 0.045f) * sH;
        float leadZ = wideReady ? +0.20f * sH : +0.06f * sH;
        float trailZ = wideReady ? -0.18f * sH : -0.05f * sH;

        return new ParametricWeaponHandlingSample
        {
            Active = true,
            DriveLegs = true,
            LeftLeg = MakeLimb(new Vector3(+stanceW, footY, leadZ), NormalizeSafe(new(+0.18f, 0.10f, +0.98f), Vector3.UnitZ)),
            RightLeg = MakeLimb(new Vector3(-stanceW, footY, trailZ), NormalizeSafe(new(-0.18f, 0.10f, +0.98f), Vector3.UnitZ)),
            RightArm = MakeLimb(new Vector3(-0.24f * sH, 1.00f * sH, 0.12f * sH), NormalizeSafe(new(-0.76f, -0.52f, -0.38f), -Vector3.UnitX)),
            LeftArm = MakeLimb(new Vector3(+0.24f * sH, 1.00f * sH, 0.12f * sH), NormalizeSafe(new(+0.76f, -0.52f, -0.38f), Vector3.UnitX)),
            WeaponRotChar = Quaternion.Identity,
            SlingTopology = WeaponSlingTopology.CrossBodyFront,
        };
    }

    private static ParametricWeaponHandlingSample BlendSamples(
        in ParametricWeaponHandlingSample a, in ParametricWeaponHandlingSample b, float u)
    {
        var s = b;
        s.PelvisOffset = Vector3.Lerp(a.PelvisOffset, b.PelvisOffset, u);
        s.PelvisPitchRad = float.Lerp(a.PelvisPitchRad, b.PelvisPitchRad, u);
        s.PelvisYawRad = float.Lerp(a.PelvisYawRad, b.PelvisYawRad, u);
        s.PelvisRollRad = float.Lerp(a.PelvisRollRad, b.PelvisRollRad, u);
        s.SpinePitchRad = float.Lerp(a.SpinePitchRad, b.SpinePitchRad, u);
        s.SpineYawRad = float.Lerp(a.SpineYawRad, b.SpineYawRad, u);
        s.ChestPitchRad = float.Lerp(a.ChestPitchRad, b.ChestPitchRad, u);
        s.ChestYawRad = float.Lerp(a.ChestYawRad, b.ChestYawRad, u);
        s.NeckPitchRad = float.Lerp(a.NeckPitchRad, b.NeckPitchRad, u);
        s.NeckYawRad = float.Lerp(a.NeckYawRad, b.NeckYawRad, u);
        s.HeadPitchRad = float.Lerp(a.HeadPitchRad, b.HeadPitchRad, u);
        s.HeadYawRad = float.Lerp(a.HeadYawRad, b.HeadYawRad, u);
        s.HeadRollRad = float.Lerp(a.HeadRollRad, b.HeadRollRad, u);
        s.LeftLeg = MakeLimb(Vector3.Lerp(a.LeftLeg.EndTarget, b.LeftLeg.EndTarget, u), NormalizeSafe(Vector3.Lerp(a.LeftLeg.PoleDir, b.LeftLeg.PoleDir, u), Vector3.UnitZ));
        s.RightLeg = MakeLimb(Vector3.Lerp(a.RightLeg.EndTarget, b.RightLeg.EndTarget, u), NormalizeSafe(Vector3.Lerp(a.RightLeg.PoleDir, b.RightLeg.PoleDir, u), Vector3.UnitZ));
        s.LeftArm = MakeLimb(Vector3.Lerp(a.LeftArm.EndTarget, b.LeftArm.EndTarget, u), NormalizeSafe(Vector3.Lerp(a.LeftArm.PoleDir, b.LeftArm.PoleDir, u), Vector3.UnitX));
        s.RightArm = MakeLimb(Vector3.Lerp(a.RightArm.EndTarget, b.RightArm.EndTarget, u), NormalizeSafe(Vector3.Lerp(a.RightArm.PoleDir, b.RightArm.PoleDir, u), -Vector3.UnitX));
        s.WeaponPosChar = Vector3.Lerp(a.WeaponPosChar, b.WeaponPosChar, u);
        s.WeaponRotChar = Quaternion.Normalize(Quaternion.Slerp(a.WeaponRotChar, b.WeaponRotChar, u));
        s.RightHandOnWeapon = u >= 0.25f ? b.RightHandOnWeapon : a.RightHandOnWeapon;
        s.LeftHandOnWeapon = u >= 0.30f ? b.LeftHandOnWeapon : a.LeftHandOnWeapon;
        s.RightHandCurl = float.Lerp(a.RightHandCurl, b.RightHandCurl, u);
        s.LeftHandCurl = float.Lerp(a.LeftHandCurl, b.LeftHandCurl, u);
        s.SlingTopology = u >= 0.5f ? b.SlingTopology : a.SlingTopology;
        s.SlingLoopOpen = float.Lerp(a.SlingLoopOpen, b.SlingLoopOpen, u);
        s.SlingSlack = float.Lerp(a.SlingSlack, b.SlingSlack, u);
        return s;
    }

    private static Quaternion WeaponEuler(float pitchXRad, float yawYRad, float rollZRad)
    {
        // Row-vector order: local roll -> pitch -> yaw
        Quaternion qRoll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rollZRad);
        Quaternion qPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchXRad);
        Quaternion qYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawYRad);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(qRoll, qPitch), qYaw));
    }

    private static void MirrorSample(ref ParametricWeaponHandlingSample s)
    {
        static Vector3 FX(Vector3 v) => new(-v.X, v.Y, v.Z);
        s.PelvisOffset = FX(s.PelvisOffset);
        s.PelvisYawRad = -s.PelvisYawRad; s.PelvisRollRad = -s.PelvisRollRad;
        s.SpineYawRad = -s.SpineYawRad; s.SpineRollRad = -s.SpineRollRad;
        s.ChestYawRad = -s.ChestYawRad; s.ChestRollRad = -s.ChestRollRad;
        s.NeckYawRad = -s.NeckYawRad; s.NeckRollRad = -s.NeckRollRad;
        s.HeadYawRad = -s.HeadYawRad; s.HeadRollRad = -s.HeadRollRad;
        (s.LeftLeg, s.RightLeg) = (MakeLimb(FX(s.RightLeg.EndTarget), FX(s.RightLeg.PoleDir)), MakeLimb(FX(s.LeftLeg.EndTarget), FX(s.LeftLeg.PoleDir)));
        (s.LeftArm, s.RightArm) = (MakeLimb(FX(s.RightArm.EndTarget), FX(s.RightArm.PoleDir)), MakeLimb(FX(s.LeftArm.EndTarget), FX(s.LeftArm.PoleDir)));
        s.WeaponPosChar = FX(s.WeaponPosChar);
        s.WeaponRotChar = new Quaternion(s.WeaponRotChar.X, -s.WeaponRotChar.Y, -s.WeaponRotChar.Z, s.WeaponRotChar.W);
    }

    private static ParametricCombatLimb MakeLimb(Vector3 endTarget, Vector3 poleDir) =>
        new() { EndTarget = endTarget, PoleDir = poleDir };

    private static float Smooth01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    private static Vector3 QuadBezier(Vector3 p0, Vector3 p1, Vector3 p2, float t)
    {
        float u = 1f - t;
        return u * u * p0 + 2f * u * t * p1 + t * t * p2;
    }

    private static Vector3 NormalizeSafe(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;
}

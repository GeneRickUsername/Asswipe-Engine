using System.Numerics;

namespace Asswipe.Shared.Animation;

/// <summary>Primary biomechanical swimming mode evaluated by <see cref="ParametricSwimModel"/>.</summary>
public enum SwimStrokeKind
{
    Tread,
    Breaststroke,
    Sidestroke,
    UnderwaterBreaststroke,
    Flail,
}

/// <summary>
/// Per-frame inputs to <see cref="ParametricSwimModel"/>. Supports continuous blending across Treading Water (Eggbeater),
/// Breaststroke (Surface &amp; Underwater Dive), Sidestroke (Left or Right side), and Sinking Flail.
/// </summary>
public struct ParametricSwimInput
{
    /// <summary>Normalized 0..1 phase of the Treading Water (Eggbeater + Scull) cycle.</summary>
    public float TreadPhase;
    /// <summary>Normalized 0..1 phase of the Breaststroke / Sidestroke propulsion cycle.</summary>
    public float StrokePhase;
    /// <summary>Normalized 0..1 phase of the Sinking Flail cycle.</summary>
    public float FlailPhase;

    /// <summary>0 = Treading water (upright eggbeater), 1 = Active forward/lateral propulsion stroke.</summary>
    public float StrokingWeight;
    /// <summary>Sidestroke lateral blend: 0 = Breaststroke, +1 = Sidestroke lying on right side (left shoulder up), -1 = lying on left side (right shoulder up).</summary>
    public float AsideWeight;
    /// <summary>0 = Surface swimming (with breaststroke breath lift), 1 = Fully submerged underwater dive/swim (arrow-straight streamline).</summary>
    public float SubmergedWeight;
    /// <summary>Additional dive/climb pitch angle in radians (+ pitches nose downward into a dive, - pitches nose upward toward surface).</summary>
    public float PitchDownRad;
    /// <summary>0..1 blend into frantic sinking / drowning flail.</summary>
    public float FlailWeight;
    /// <summary>0..1 sprint / hurry effort scale (deepens pull &amp; kick amplitude slightly).</summary>
    public float Effort;
}

/// <summary>Explicit character-space target for a swimming arm or leg (2-bone IK target + anatomical hinge pole).</summary>
public struct ParametricSwimLimbTarget
{
    /// <summary>Target wrist (arm) or ankle (leg) position in character space (+X left, +Y up, +Z forward).</summary>
    public Vector3 EndTarget;
    /// <summary>Anatomical elbow or knee pole direction hint in character space.</summary>
    public Vector3 PoleDir;
    /// <summary>Ankle pitch (+ = plantarflexed toes pointed back, - = dorsiflexed toes hooked to catch water) or wrist catch pitch (radians).</summary>
    public float EndPitchRad;
    /// <summary>Ankle eversion/inversion or wrist scull roll angle (radians) to orient the cupped palm/instep against water flow.</summary>
    public float EndRollRad;
}

/// <summary>
/// Full-body biomechanical swimming pose sample in character space (+X left, +Y up, +Z forward),
/// ready for direct root transform + spine articulation + 2-bone IK limb solving + cupped hand curl.
/// </summary>
public struct ParametricSwimSample
{
    /// <summary>Target pelvis height in character space (m) relative to rig origin.</summary>
    public float PelvisHeight;
    /// <summary>Cyclic surge/bob offset of pelvis in character space (m).</summary>
    public Vector3 PelvisOffset;

    /// <summary>Forward sagittal pitch of the trunk from upright (rad): ~+14° for treading, ~+84° for prone breaststroke/sidestroke.</summary>
    public float TrunkPitchRad;
    /// <summary>Longitudinal body roll applied BEFORE pitch (rad): 0° for breaststroke/tread, ±78° for sidestroke (+ = right side down, - = left side down).</summary>
    public float SpineRollRad;
    /// <summary>Minor dynamic yaw/roll oscillation around character Y/Z (rad).</summary>
    public float TrunkYawRad;
    public float TrunkRollRad;

    /// <summary>Lumbar spine, thoracic chest, neck, and head articulations in character space (rad).</summary>
    public float SpinePitchRad, SpineYawRad, SpineRollCharRad;
    public float ChestPitchRad, ChestYawRad, ChestRollCharRad;
    public float NeckPitchRad, NeckYawRad, NeckRollCharRad;
    public float HeadPitchRad, HeadYawRad, HeadRollCharRad;

    /// <summary>Cupped-hand finger flexion (0 = flat open, ~0.26 = hydrodynamic cupped paddle, ~0.55 = frantic flail).</summary>
    public float HandCupCurl;

    /// <summary>Evaluated arm and leg targets in character space (populated using live post-trunk shoulder &amp; hip sockets).</summary>
    public ParametricSwimLimbTarget LeftArm;
    public ParametricSwimLimbTarget RightArm;
    public ParametricSwimLimbTarget LeftLeg;
    public ParametricSwimLimbTarget RightLeg;
}

/// <summary>
/// Research-grounded zero-keyframe procedural swimming kinematics:
/// <list type="bullet">
/// <item><b>Breaststroke</b> (Chollet et al. 2004; Seifert &amp; Chollet 2005): strict Pull -&gt; Breathe -&gt; Kick -&gt; Glide phase separation
/// (high-elbow wide outsweep while legs stay streamlined, insweep + thoracic breath lift, rapid arm recovery shoot paired with narrow-knee
/// heel draw and ankle eversion, explosive circular whip/frog kick while arms lock forward in streamline).</item>
/// <item><b>Sidestroke</b> (American Red Cross / US Navy Combat Sidestroke): 78° longitudinal side-roll, bottom lead-arm oar pull paired with
/// top trail-arm chest slide, hands meeting at chest as legs cock into an asymmetric scissor (top leg forward, bottom leg back),
/// followed by simultaneous scissor snap + trail-arm hip push + lead-arm forward streamline reach.</item>
/// <item><b>Treading Water</b> (Sanders 1999; Homma &amp; Takagi 2013; Kawai et al.): upright 180° out-of-phase alternating eggbeater kick
/// (abducted thighs, continuous oval foot orbits with dorsiflexed out-kick) paired with chest-depth horizontal figure-8 hand sculling.</item>
/// <item><b>Underwater Dive / Breaststroke</b>: full 3D pitch alignment along dive vector with surface breath-lift suppressed.</item>
/// <item><b>Sinking Flail</b>: frantic high-chin asymmetric arm slapping and bicycle kicks.</item>
/// </list>
/// </summary>
public static class ParametricSwimModel
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>
    /// Evaluates trunk/spine/head scalars AND limb targets relative to the provided live post-trunk shoulder and hip sockets.
    /// Call once with nominal sockets to orient the trunk, then re-evaluate with exact live <c>upper_arm.*</c> and <c>thigh.*</c> positions!
    /// </summary>
    public static ParametricSwimSample Evaluate(
        in ParametricSwimInput input,
        Vector3 leftShoulder, Vector3 rightShoulder,
        Vector3 leftHip, Vector3 rightHip,
        float armLength = 0.58f, float legLength = 0.86f)
    {
        float strokeW = Smooth01(Math.Clamp(input.StrokingWeight, 0f, 1f));
        float asideAbs = Smooth01(Math.Clamp(MathF.Abs(input.AsideWeight), 0f, 1f));
        float asideSign = input.AsideWeight >= 0f ? 1f : -1f;
        float flailW = Smooth01(Math.Clamp(input.FlailWeight, 0f, 1f));
        float subW = Math.Clamp(input.SubmergedWeight, 0f, 1f);
        float effort = Math.Clamp(input.Effort, 0f, 1f);

        // Evaluate active basis modes and blend smoothly so transitioning Tread <-> Breaststroke <-> Sidestroke <-> Flail never pops!
        ParametricSwimSample tread = EvaluateTread(input.TreadPhase, effort, leftShoulder, rightShoulder, leftHip, rightHip, armLength, legLength);
        ParametricSwimSample swim;
        if (strokeW > 1e-4f)
        {
            ParametricSwimSample breast = EvaluateBreaststroke(input.StrokePhase, subW, input.PitchDownRad, effort, leftShoulder, rightShoulder, leftHip, rightHip, armLength, legLength);
            if (asideAbs > 1e-4f)
            {
                ParametricSwimSample side = EvaluateSidestroke(input.StrokePhase, asideSign, subW, input.PitchDownRad, effort, leftShoulder, rightShoulder, leftHip, rightHip, armLength, legLength);
                swim = BlendSample(in breast, in side, asideAbs);
            }
            else
            {
                swim = breast;
            }
            swim = BlendSample(in tread, in swim, strokeW);
        }
        else
        {
            swim = tread;
        }

        if (flailW > 1e-4f)
        {
            ParametricSwimSample flail = EvaluateFlail(input.FlailPhase, leftShoulder, rightShoulder, leftHip, rightHip, armLength, legLength);
            swim = BlendSample(in swim, in flail, flailW);
        }

        return swim;
    }

    // =========================================================================================================
    // 1. BREASTSTROKE (Streamline Glide -> Outsweep -> Insweep + Breath Lift -> Recovery + Whip-Kick Cock -> Whip Kick)
    // =========================================================================================================

    private static ParametricSwimSample EvaluateBreaststroke(
        float phaseRaw, float submerged, float pitchDownRad, float effort,
        Vector3 lSh, Vector3 rSh, Vector3 lHip, Vector3 rHip,
        float armLen, float legLen)
    {
        float p = Wrap01(phaseRaw);
        float breathAllow = 1f - Smooth01(submerged);
        float drive = 1f + 0.14f * effort;
        float divePitch = Math.Clamp(pitchDownRad, -65f * Deg, 65f * Deg);

        // --- Phase envelopes (Chollet / Seifert Index of Coordination: Pull -> Breathe -> Kick -> Glide) ---
        // 0.00..0.16 Glide
        // 0.16..0.38 Wide Outsweep & High-Elbow Catch (legs straight!)
        // 0.38..0.56 Insweep under chest + Breath Lift (head & shoulders rise cleanly above surface!)
        // 0.56..0.74 Arm Recovery Shoot forward + Whip-Kick Heel Draw (heels to glutes, knees narrow, ankles everted!)
        // 0.74..0.94 Explosive Circular Frog/Whip Kick -> Snap shut into Glide (arms locked straight forward!)

        float outSweepW = Pulse(p, 0.18f, 0.36f, 0.52f);         // Peaks ~0.36 (Frame 3 wide Y-catch; Frame 2 stays streamlined catch!)
        float inSweepW = Pulse(p, 0.38f, 0.52f, 0.66f);          // Peaks ~0.52 (Frame 4 tucked under chest + breath)
        float breathW = Pulse(p, 0.32f, 0.51f, 0.70f) * breathAllow;
        float heelDrawW = Pulse(p, 0.54f, 0.68f, 0.80f);         // Peaks ~0.68 (Frame 5 heels pulled up to glutes)
        float whipWideW = Pulse(p, 0.70f, 0.83f, 0.96f);         // Peaks ~0.83 (Frame 6 wide V frog-kick thrust)
        float kickSnapW = Pulse(p, 0.84f, 0.92f, 1.00f);

        // Trunk pitch: razor-flat horizontal prone (+88 deg) in glide/outsweep/kick; pitches UP cleanly to ~+66 deg during breath lift!
        float trunkPitch = (88f - 22f * breathW - 4f * heelDrawW) * Deg + divePitch;
        float spineExt = (-8f * breathW - 2f * outSweepW) * Deg;  // Negative X = dorsal arch lifting shoulders & chest cleanly above waterline
        float chestExt = (-11f * breathW - 3f * outSweepW) * Deg;
        // During glide/kick head stays inline looking down-forward; during breath lift head levels eyes over the surface!
        float neckPitch = (-6f * (1f - breathW) - 16f * breathW - 5f * outSweepW) * Deg;
        float headPitch = (-4f * (1f - breathW) - 10f * breathW) * Deg;

        // Subtle propulsion surge & heave: chest rises gently during breath lift, hips dip slightly during kick cock
        float pelvisHeight = 0.94f + 0.03f * breathW - 0.04f * heelDrawW;
        Vector3 pelvisOffset = new(0f, 0f, (0.06f * whipWideW - 0.04f * heelDrawW) * drive);

        // --- ARMS (Symmetric, cupped palms, straight arrow streamline -> wide V outsweep -> tucked chest insweep -> straight shoot) ---
        // Full 1.02*armLen forward extension in Glide/Shoot/Kick keeps elbows locked arrow-straight (matching Reference Top/Side Frames 1, 5, 6)!
        float armForwardFrac = 1.02f
            - 0.56f * outSweepW
            - 0.72f * inSweepW;
        float armLateralOut = 0.00f
            + 0.90f * outSweepW * drive
            - 0.14f * inSweepW; // pulls inward under chest/lower ribs
        float armDropY = 0.01f
            - 0.24f * outSweepW * drive
            - 0.48f * inSweepW * drive;

        // Rapid forward recovery shoot between insweep and whip kick
        float shootW = Pulse(p, 0.56f, 0.66f, 0.76f);
        armLateralOut *= (1f - 0.65f * shootW);
        armDropY = float.Lerp(armDropY, -0.02f, shootW * 0.75f);
        armForwardFrac = Math.Clamp(armForwardFrac + 0.24f * shootW, 0.22f, 1.02f);

        // Keep hands near shoulder-aligned narrow lane in glide (-0.015m) so elbows never bow outward!
        Vector3 lHandRel = new(
            -0.015f + armLateralOut * armLen,
            armDropY * armLen,
            armForwardFrac * armLen);
        Vector3 rHandRel = new(
            +0.015f - armLateralOut * armLen,
            armDropY * armLen,
            armForwardFrac * armLen);

        if (MathF.Abs(divePitch) > 1e-4f)
        {
            Quaternion diveQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, divePitch);
            lHandRel = Vector3.Transform(lHandRel, diveQ);
            rHandRel = Vector3.Transform(rHandRel, diveQ);
        }

        // High-elbow pole: elbows stay HIGH (+Y) and OUTWARD (±X) during outsweep catch, tuck tightly down-back under ribs during insweep!
        Vector3 lArmPole = Vector3.Normalize(new Vector3(
            0.78f + 0.28f * outSweepW - 0.25f * inSweepW,
            0.42f * outSweepW - 0.68f * inSweepW + 0.08f,
            -0.20f - 0.52f * inSweepW));
        Vector3 rArmPole = new(-lArmPole.X, lArmPole.Y, lArmPole.Z);

        // Cupped wrist pitch & outward pitch during outsweep catch / inward scull during insweep
        float wristPitch = (12f + 26f * outSweepW + 18f * inSweepW) * Deg;
        float wristRoll = (38f * outSweepW - 32f * inSweepW) * Deg;

        // --- LEGS (Razor-straight during Glide/Catch/Outsweep/Insweep -> Narrow-Knee Heel Draw -> Wide Circular Whip Kick!) ---
        // 1.01*legLen in Glide/Outsweep/Insweep prevents any premature knee dip so legs form a straight hydrodynamic line!
        float legBackFrac = 1.01f
            - 0.56f * heelDrawW * drive
            - 0.20f * whipWideW * drive;
        float footOutX = 0.00f
            + 0.11f * heelDrawW
            + 0.48f * whipWideW * drive;
        float footDropY = -0.01f
            + 0.04f * heelDrawW       // heels draw UP toward surface while knees dip down!
            - 0.14f * whipWideW * drive;

        Vector3 lFootRel = new(+footOutX * legLen, footDropY * legLen, -legBackFrac * legLen);
        Vector3 rFootRel = new(-footOutX * legLen, footDropY * legLen, -legBackFrac * legLen);
        if (MathF.Abs(divePitch) > 1e-4f)
        {
            Quaternion diveQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, divePitch);
            lFootRel = Vector3.Transform(lFootRel, diveQ);
            rFootRel = Vector3.Transform(rFootRel, diveQ);
        }

        // Knee poles: in prone position, knees naturally bend DOWNWARD (-Y) and splay OUTWARD (±X) during whip kick!
        float kneeOut = 0.18f + 0.18f * heelDrawW + 0.65f * whipWideW;
        Vector3 lLegPole = Vector3.Normalize(new Vector3(+kneeOut, -0.94f, -0.12f * heelDrawW));
        Vector3 rLegPole = Vector3.Normalize(new Vector3(-kneeOut, -0.94f, -0.12f * heelDrawW));

        // Ankle kinematics: sleek plantarflexion (+46° streamlined toes trailing back) in glide/snap; dorsiflexed (-24°) & everted (35°) during catch!
        float catchAnkle = Math.Clamp(heelDrawW * 0.95f + whipWideW * 0.80f - kickSnapW * 0.85f, 0f, 1f);
        float anklePitch = float.Lerp(46f * Deg, -24f * Deg, catchAnkle);
        float ankleEversion = 35f * Deg * catchAnkle;

        return new ParametricSwimSample
        {
            PelvisHeight = pelvisHeight,
            PelvisOffset = pelvisOffset,
            TrunkPitchRad = trunkPitch,
            SpineRollRad = 0f,
            TrunkYawRad = 0f,
            TrunkRollRad = 0f,
            SpinePitchRad = spineExt,
            ChestPitchRad = chestExt,
            NeckPitchRad = neckPitch,
            HeadPitchRad = headPitch,
            HandCupCurl = 0.28f + 0.08f * (outSweepW + inSweepW),
            LeftArm = new ParametricSwimLimbTarget
            {
                EndTarget = lSh + lHandRel,
                PoleDir = lArmPole,
                EndPitchRad = wristPitch,
                EndRollRad = +wristRoll,
            },
            RightArm = new ParametricSwimLimbTarget
            {
                EndTarget = rSh + rHandRel,
                PoleDir = rArmPole,
                EndPitchRad = wristPitch,
                EndRollRad = -wristRoll,
            },
            LeftLeg = new ParametricSwimLimbTarget
            {
                EndTarget = lHip + lFootRel,
                PoleDir = lLegPole,
                EndPitchRad = anklePitch,
                EndRollRad = +ankleEversion,
            },
            RightLeg = new ParametricSwimLimbTarget
            {
                EndTarget = rHip + rFootRel,
                PoleDir = rLegPole,
                EndPitchRad = anklePitch,
                EndRollRad = -ankleEversion,
            },
        };
    }

    // =========================================================================================================
    // 2. SIDESTROKE (Side-Glide -> Lead Oar Pull / Trail Slide -> Chest Meet + Scissor Cock -> Simultaneous Snap)
    // =========================================================================================================

    private static ParametricSwimSample EvaluateSidestroke(
        float phaseRaw, float asideSign, float submerged, float pitchDownRad, float effort,
        Vector3 lSh, Vector3 rSh, Vector3 lHip, Vector3 rHip,
        float armLen, float legLen)
    {
        float p = Wrap01(phaseRaw);
        float s = asideSign >= 0f ? 1f : -1f; // +1 = lying on RIGHT side (Right = bottom/lead, Left = top/trail, chest faces +X)
        float drive = 1f + 0.12f * effort;
        float divePitch = Math.Clamp(pitchDownRad, -55f * Deg, 55f * Deg);

        // Longitudinal roll around standing +Y BEFORE forward +X pitch:
        // s = +1 -> +78 deg -> shoulder.L goes UP (+Y, top/trail), shoulder.R goes DOWN (-Y, bottom/lead), chest faces +X!
        // s = -1 -> -78 deg -> shoulder.R goes UP (+Y, top/trail), shoulder.L goes DOWN (-Y, bottom/lead), chest faces -X!
        float spineRoll = s * 78f * Deg;
        float trunkPitch = 84f * Deg + divePitch;

        // Phase windows matching the 6-frame Sidestroke reference sequence:
        // 0.00..0.16 Side-Glide: Lead arm straight forward (+Z), Trail arm straight along hip (-Z), legs stacked straight (-Z)
        // 0.16..0.44 Lead-Arm Oar Pull (deep down -Y & back) + Trail-Arm Slide forward across chest
        // 0.44..0.64 Chest Meet (both hands meet in front of sternum) + Asymmetric Scissor Kick Cock (top leg forward, bottom leg back)
        // 0.64..0.86 Simultaneous Power Snap (Trail arm pushes down-back through water, Lead arm shoots forward, Scissor legs whip shut!)
        // 0.86..1.00 Side-Glide
        float leadOarW = Pulse(p, 0.14f, 0.36f, 0.56f);        // Frame 3: deep vertical oar sweep of bottom arm
        float chestMeetW = Pulse(p, 0.38f, 0.54f, 0.72f);      // Frame 4: hands meet at chest
        float trailPushW = Pulse(p, 0.58f, 0.72f, 0.88f);      // Frame 5: top arm thrusts down/back toward hip
        float scissorCockW = Pulse(p, 0.30f, 0.58f, 0.84f);    // Frame 3 early bend -> Frame 4-5 wide asymmetric scissor!
        float scissorSnapW = Pulse(p, 0.66f, 0.78f, 0.92f);    // Frame 5 active whip closure -> Frame 6 rigid glide!

        // Subtle counter-roll of chest slightly toward waterline during chest meet, head resting comfortably on bottom shoulder
        float chestRoll = -s * 8f * Deg * chestMeetW;
        float neckLift = (-10f * (1f - submerged) - 3f * submerged) * Deg;
        float headLift = (-6f * (1f - submerged)) * Deg;
        float headYaw = s * 8f * Deg * (1f - submerged);

        // Chest-facing horizontal axis in character space: +s * X (when s=+1, chest faces +X; back faces -X!)
        // --- BOTTOM (LEAD) ARM: Glide (straight +Z) -> Deep Oar Pull (-Y) -> Chest Meet -> Shoot Forward (+Z) ---
        float leadFwd = 1.01f
            - 0.78f * leadOarW
            - 0.62f * chestMeetW;
        leadFwd = Math.Clamp(leadFwd, 0.08f, 1.01f);
        float leadDown = 0.00f
            - 0.95f * leadOarW * drive     // Frame 3 dramatic deep vertical oar pull straight down into water!
            - 0.18f * chestMeetW;
        float leadChest = 0.02f
            + 0.10f * leadOarW
            + 0.42f * chestMeetW;          // curves in front of chest to meet trail hand!

        Vector3 leadArmRel = new(s * leadChest * armLen, leadDown * armLen, leadFwd * armLen);
        Vector3 leadArmPole = Vector3.Normalize(new Vector3(s * 0.20f, -0.92f, -0.35f * chestMeetW - 0.12f));

        // --- TOP (TRAIL) ARM: Glide (straight -Z along hip) -> Chest Slide -> Chest Meet -> Deep Down-Back Push (-Y, -Z) ---
        float slideProgress = Pulse(p, 0.20f, 0.54f, 0.76f);
        float trailFwd = float.Lerp(-0.98f, +0.44f, slideProgress);
        float trailChest = 0.04f + 0.50f * slideProgress + 0.22f * trailPushW;
        float trailY = -0.04f - 0.34f * chestMeetW - 0.56f * trailPushW; // Frame 5 drives hand downward-back through water!

        Vector3 trailArmRel = new(s * trailChest * armLen, trailY * armLen, trailFwd * armLen);
        // Keep top elbow gracefully tucked in front of chest/side (+s*X) instead of sticking straight up above the back!
        Vector3 trailArmPole = Vector3.Normalize(new Vector3(s * 0.86f, 0.22f + 0.18f * trailPushW, -0.40f));

        // --- ASYMMETRIC SCISSOR KICK ---
        // Frame 1-2: stacked straight (-1.00*legLen Z). Frame 3: gentle knee bend begins.
        // Frame 4-5: dramatic wide scissor V (top leg flexes forward toward chest +s*X, bottom leg sweeps behind spine -s*X)!
        // Frame 6: snaps cleanly shut into straight Side-Glide!
        float openScissor = Math.Clamp(scissorCockW * 0.95f + 0.35f * scissorSnapW, 0f, 1.05f);

        // Top leg (chest-side forward kick):
        float topLegChest = (0.02f + 0.56f * openScissor * drive);
        float topLegBack = float.Lerp(1.00f, 0.46f, scissorCockW) + 0.20f * scissorSnapW;
        topLegBack = Math.Clamp(topLegBack, 0.42f, 1.00f);
        float topLegY = 0.02f + 0.08f * scissorCockW;
        Vector3 topLegRel = new(s * topLegChest * legLen, topLegY * legLen, -topLegBack * legLen);
        Vector3 topLegPole = Vector3.Normalize(new Vector3(s * 0.95f, 0.24f, 0.18f * scissorCockW));

        // Bottom leg (back-side rear kick):
        float botLegChest = -(0.02f + 0.50f * openScissor * drive);
        float botLegBack = float.Lerp(1.00f, 0.52f, scissorCockW) + 0.18f * scissorSnapW;
        botLegBack = Math.Clamp(botLegBack, 0.46f, 1.00f);
        float botLegY = -0.02f - 0.06f * scissorCockW;
        Vector3 botLegRel = new(s * botLegChest * legLen, botLegY * legLen, -botLegBack * legLen);
        Vector3 botLegPole = Vector3.Normalize(new Vector3(s * 0.88f, -0.35f, -0.25f));

        if (MathF.Abs(divePitch) > 1e-4f)
        {
            Quaternion diveQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, divePitch);
            leadArmRel = Vector3.Transform(leadArmRel, diveQ);
            trailArmRel = Vector3.Transform(trailArmRel, diveQ);
            topLegRel = Vector3.Transform(topLegRel, diveQ);
            botLegRel = Vector3.Transform(botLegRel, diveQ);
        }

        float ankleTop = float.Lerp(56f * Deg, -18f * Deg, scissorCockW);
        float ankleBot = float.Lerp(58f * Deg, 38f * Deg, scissorCockW);

        // Assign Left/Right depending on which side the swimmer is lying on:
        // s = +1 (right side down): Left = Top/Trail, Right = Bottom/Lead
        // s = -1 (left side down):  Left = Bottom/Lead, Right = Top/Trail
        ParametricSwimLimbTarget leftArm = s > 0f
            ? new ParametricSwimLimbTarget { EndTarget = lSh + trailArmRel, PoleDir = trailArmPole, EndPitchRad = 24f * Deg * trailPushW, EndRollRad = s * 22f * Deg }
            : new ParametricSwimLimbTarget { EndTarget = lSh + leadArmRel, PoleDir = leadArmPole, EndPitchRad = 28f * Deg * leadOarW, EndRollRad = s * 28f * Deg };
        ParametricSwimLimbTarget rightArm = s > 0f
            ? new ParametricSwimLimbTarget { EndTarget = rSh + leadArmRel, PoleDir = leadArmPole, EndPitchRad = 28f * Deg * leadOarW, EndRollRad = -s * 28f * Deg }
            : new ParametricSwimLimbTarget { EndTarget = rSh + trailArmRel, PoleDir = trailArmPole, EndPitchRad = 24f * Deg * trailPushW, EndRollRad = -s * 22f * Deg };

        ParametricSwimLimbTarget leftLeg = s > 0f
            ? new ParametricSwimLimbTarget { EndTarget = lHip + topLegRel, PoleDir = topLegPole, EndPitchRad = ankleTop, EndRollRad = 0f }
            : new ParametricSwimLimbTarget { EndTarget = lHip + botLegRel, PoleDir = botLegPole, EndPitchRad = ankleBot, EndRollRad = 0f };
        ParametricSwimLimbTarget rightLeg = s > 0f
            ? new ParametricSwimLimbTarget { EndTarget = rHip + botLegRel, PoleDir = botLegPole, EndPitchRad = ankleBot, EndRollRad = 0f }
            : new ParametricSwimLimbTarget { EndTarget = rHip + topLegRel, PoleDir = topLegPole, EndPitchRad = ankleTop, EndRollRad = 0f };

        return new ParametricSwimSample
        {
            PelvisHeight = 0.94f,
            PelvisOffset = new Vector3(0f, 0f, 0.05f * scissorSnapW - 0.03f * scissorCockW),
            TrunkPitchRad = trunkPitch,
            SpineRollRad = spineRoll,
            TrunkYawRad = 0f,
            TrunkRollRad = 0f,
            SpinePitchRad = -4f * Deg,
            ChestPitchRad = -4f * Deg,
            ChestRollCharRad = chestRoll,
            NeckPitchRad = neckLift,
            HeadPitchRad = headLift,
            HeadYawRad = headYaw,
            HandCupCurl = 0.26f + 0.08f * (leadOarW + trailPushW),
            LeftArm = leftArm,
            RightArm = rightArm,
            LeftLeg = leftLeg,
            RightLeg = rightLeg,
        };
    }

    // =========================================================================================================
    // 3. TREADING WATER — EGGBEATER KICK + HORIZONTAL FIGURE-8 HAND SCULLING
    // =========================================================================================================

    private static ParametricSwimSample EvaluateTread(
        float phaseRaw, float effort,
        Vector3 lSh, Vector3 rSh, Vector3 lHip, Vector3 rHip,
        float armLen, float legLen)
    {
        float p = Wrap01(phaseRaw);
        float aL = p * MathF.Tau;
        float aR = (p + 0.5f) * MathF.Tau; // Exact 180° alternating eggbeater phase!
        float amp = 1f + 0.14f * effort;

        // Upright torso with subtle 14° forward athletic lean, very small vertical bob (eggbeater maintains steady head height!)
        float bobY = 0.025f * MathF.Sin(aL * 2f);
        float hipYaw = 6f * Deg * MathF.Sin(aL);
        float trunkPitch = 14f * Deg;

        // --- HORIZONTAL SCULLING HANDS (Chest depth, elbows bent ~75°, smooth out-sweep / in-sweep figure-8) ---
        // Left & right arms scull symmetrically in horizontal arcs at chest height, generating continuous upward lift!
        float scullOut = 0.5f + 0.5f * MathF.Sin(aL);           // 0 = inner sweep near chest, 1 = wide lateral sweep
        float scullVert = MathF.Cos(aL) * 0.06f * armLen;       // subtle figure-8 depth undulation
        float handOutX = (0.14f + 0.50f * scullOut * amp) * armLen;
        float handFwdZ = (0.44f - 0.16f * scullOut) * armLen;
        float handDropY = -0.38f * armLen + scullVert;

        Vector3 lHand = lSh + new Vector3(+handOutX, handDropY, handFwdZ);
        Vector3 rHand = rSh + new Vector3(-handOutX, handDropY, handFwdZ);
        Vector3 lArmPole = Vector3.Normalize(new Vector3(+0.78f, -0.45f, -0.42f));
        Vector3 rArmPole = Vector3.Normalize(new Vector3(-0.78f, -0.45f, -0.42f));

        // Palm pitches into sweep velocity (~40° angle of attack for hydrodynamic lift!)
        float scullVel = MathF.Cos(aL);
        float wristRoll = 38f * Deg * scullVel;

        // --- EGGBEATER KICK LEGS (Thighs abducted ~30°, flexed ~48°; feet trace alternating wide ovals) ---
        ParametricSwimLimbTarget EvalEggbeaterLeg(Vector3 hip, float sideSign, float angle)
        {
            // cos > 0 = out-kick / power phase (foot sweeps wide laterally & downward pushing water!)
            // cos < 0 = in-kick / recovery phase (foot sweeps inward toward centerline & higher!)
            float c = MathF.Cos(angle);
            float sn = MathF.Sin(angle);
            float outKick = 0.5f + 0.5f * c; // 0..1

            float fx = sideSign * (0.10f + 0.34f * outKick * amp) * legLen;
            float fy = (-0.64f - 0.18f * MathF.Max(0f, sn) * amp + 0.10f * MathF.Max(0f, -sn)) * legLen;
            float fz = (0.04f + 0.24f * sn * amp) * legLen;

            // Knee stays abducted outward & forward (characteristic seated-frog water-polo eggbeater silhouette!)
            Vector3 pole = Vector3.Normalize(new Vector3(sideSign * 0.68f, 0.22f, 0.70f));

            // Ankle dorsiflexes & everts during downward/outward power sweep; plantarflexes during inward recovery
            float anklePitch = float.Lerp(42f * Deg, -20f * Deg, outKick);
            float ankleRoll = sideSign * 28f * Deg * outKick;

            return new ParametricSwimLimbTarget
            {
                EndTarget = hip + new Vector3(fx, fy, fz),
                PoleDir = pole,
                EndPitchRad = anklePitch,
                EndRollRad = ankleRoll,
            };
        }

        return new ParametricSwimSample
        {
            PelvisHeight = 0.92f + bobY,
            PelvisOffset = Vector3.Zero,
            TrunkPitchRad = trunkPitch,
            SpineRollRad = 0f,
            TrunkYawRad = hipYaw,
            TrunkRollRad = 0f,
            SpinePitchRad = -3f * Deg,
            ChestPitchRad = -3f * Deg,
            ChestYawRad = -hipYaw * 0.75f,
            NeckPitchRad = -8f * Deg,
            HeadPitchRad = -6f * Deg,
            HandCupCurl = 0.26f,
            LeftArm = new ParametricSwimLimbTarget { EndTarget = lHand, PoleDir = lArmPole, EndPitchRad = 18f * Deg, EndRollRad = +wristRoll },
            RightArm = new ParametricSwimLimbTarget { EndTarget = rHand, PoleDir = rArmPole, EndPitchRad = 18f * Deg, EndRollRad = -wristRoll },
            LeftLeg = EvalEggbeaterLeg(lHip, +1f, aL),
            RightLeg = EvalEggbeaterLeg(rHip, -1f, aR),
        };
    }

    // =========================================================================================================
    // 4. SINKING / PANIC FLAIL (High-chin gasp, frantic alternating high slaps & bicycle kicks)
    // =========================================================================================================

    private static ParametricSwimSample EvaluateFlail(
        float phaseRaw,
        Vector3 lSh, Vector3 rSh, Vector3 lHip, Vector3 rHip,
        float armLen, float legLen)
    {
        float p = Wrap01(phaseRaw);
        float aL = p * MathF.Tau;
        float aR = (p + 0.44f) * MathF.Tau; // Slightly irregular panicked asymmetry

        float roll = 12f * Deg * MathF.Sin(aL);
        float pitch = -6f * Deg + 8f * Deg * MathF.Sin(aL * 2f);

        ParametricSwimLimbTarget FlailArm(Vector3 sh, float s, float a)
        {
            float up = MathF.Sin(a);
            float fwd = MathF.Cos(a);
            Vector3 rel = new(
                s * (0.34f + 0.26f * MathF.Abs(fwd)) * armLen,
                (0.18f + 0.56f * up) * armLen,
                (0.32f + 0.22f * fwd) * armLen);
            return new ParametricSwimLimbTarget
            {
                EndTarget = sh + rel,
                PoleDir = Vector3.Normalize(new Vector3(s * 0.75f, -0.35f, -0.55f)),
                EndPitchRad = 22f * Deg,
                EndRollRad = 0f,
            };
        }

        ParametricSwimLimbTarget FlailLeg(Vector3 hip, float s, float a)
        {
            float up = MathF.Sin(a);
            float fwd = MathF.Cos(a);
            Vector3 rel = new(
                s * (0.08f + 0.10f * MathF.Abs(up)) * legLen,
                (-0.62f + 0.22f * up) * legLen,
                (0.10f + 0.34f * fwd) * legLen);
            return new ParametricSwimLimbTarget
            {
                EndTarget = hip + rel,
                PoleDir = Vector3.Normalize(new Vector3(s * 0.25f, 0.20f, 0.94f)),
                EndPitchRad = 32f * Deg,
                EndRollRad = 0f,
            };
        }

        return new ParametricSwimSample
        {
            PelvisHeight = 0.88f + 0.04f * MathF.Sin(aL * 2f),
            PelvisOffset = Vector3.Zero,
            TrunkPitchRad = pitch,
            SpineRollRad = 0f,
            TrunkYawRad = 14f * Deg * MathF.Cos(aL),
            TrunkRollRad = roll,
            SpinePitchRad = -6f * Deg,
            ChestPitchRad = -8f * Deg,
            NeckPitchRad = -18f * Deg,
            HeadPitchRad = -14f * Deg, // Chin tilted sharply up gasping for air!
            HandCupCurl = 0.45f,
            LeftArm = FlailArm(lSh, +1f, aL),
            RightArm = FlailArm(rSh, -1f, aR),
            LeftLeg = FlailLeg(lHip, +1f, aL + 0.6f),
            RightLeg = FlailLeg(rHip, -1f, aR + 0.6f),
        };
    }

    // =========================================================================================================
    // Helpers
    // =========================================================================================================

    private static ParametricSwimSample BlendSample(in ParametricSwimSample a, in ParametricSwimSample b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        static ParametricSwimLimbTarget BlendLimb(in ParametricSwimLimbTarget x, in ParametricSwimLimbTarget y, float w)
        {
            Vector3 p = Vector3.Lerp(x.PoleDir, y.PoleDir, w);
            if (p.LengthSquared() < 1e-6f) p = Vector3.UnitZ;
            return new ParametricSwimLimbTarget
            {
                EndTarget = Vector3.Lerp(x.EndTarget, y.EndTarget, w),
                PoleDir = Vector3.Normalize(p),
                EndPitchRad = float.Lerp(x.EndPitchRad, y.EndPitchRad, w),
                EndRollRad = float.Lerp(x.EndRollRad, y.EndRollRad, w),
            };
        }

        return new ParametricSwimSample
        {
            PelvisHeight = float.Lerp(a.PelvisHeight, b.PelvisHeight, t),
            PelvisOffset = Vector3.Lerp(a.PelvisOffset, b.PelvisOffset, t),
            TrunkPitchRad = float.Lerp(a.TrunkPitchRad, b.TrunkPitchRad, t),
            SpineRollRad = float.Lerp(a.SpineRollRad, b.SpineRollRad, t),
            TrunkYawRad = float.Lerp(a.TrunkYawRad, b.TrunkYawRad, t),
            TrunkRollRad = float.Lerp(a.TrunkRollRad, b.TrunkRollRad, t),
            SpinePitchRad = float.Lerp(a.SpinePitchRad, b.SpinePitchRad, t),
            SpineYawRad = float.Lerp(a.SpineYawRad, b.SpineYawRad, t),
            SpineRollCharRad = float.Lerp(a.SpineRollCharRad, b.SpineRollCharRad, t),
            ChestPitchRad = float.Lerp(a.ChestPitchRad, b.ChestPitchRad, t),
            ChestYawRad = float.Lerp(a.ChestYawRad, b.ChestYawRad, t),
            ChestRollCharRad = float.Lerp(a.ChestRollCharRad, b.ChestRollCharRad, t),
            NeckPitchRad = float.Lerp(a.NeckPitchRad, b.NeckPitchRad, t),
            NeckYawRad = float.Lerp(a.NeckYawRad, b.NeckYawRad, t),
            NeckRollCharRad = float.Lerp(a.NeckRollCharRad, b.NeckRollCharRad, t),
            HeadPitchRad = float.Lerp(a.HeadPitchRad, b.HeadPitchRad, t),
            HeadYawRad = float.Lerp(a.HeadYawRad, b.HeadYawRad, t),
            HeadRollCharRad = float.Lerp(a.HeadRollCharRad, b.HeadRollCharRad, t),
            HandCupCurl = float.Lerp(a.HandCupCurl, b.HandCupCurl, t),
            LeftArm = BlendLimb(in a.LeftArm, in b.LeftArm, t),
            RightArm = BlendLimb(in a.RightArm, in b.RightArm, t),
            LeftLeg = BlendLimb(in a.LeftLeg, in b.LeftLeg, t),
            RightLeg = BlendLimb(in a.RightLeg, in b.RightLeg, t),
        };
    }

    /// <summary>Smooth C1 cyclic bump peaking at 1 at <paramref name="peak"/> over [<paramref name="start"/>, <paramref name="end"/>] with wraparound support.</summary>
    private static float Pulse(float p, float start, float peak, float end)
    {
        // Shift p into [start, start + 1)
        float d = Wrap01(p - start);
        float len = Wrap01(end - start);
        if (len <= 1e-5f || d >= len) return 0f;
        float pk = Wrap01(peak - start);
        if (pk <= 1e-5f) return 1f - Smooth01(d / len);
        if (pk >= len - 1e-5f) return Smooth01(d / len);
        return d <= pk
            ? Smooth01(d / pk)
            : 1f - Smooth01((d - pk) / (len - pk));
    }

    private static float Smooth01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    public static float Wrap01(float x)
    {
        if (!float.IsFinite(x)) return 0f;
        float r = x - MathF.Floor(x);
        return r >= 1f ? 0f : r;
    }
}

using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the pure-procedural whole-body righting &amp; crawl transition solver (Stage 3).</summary>
public struct ParametricRightingInput
{
    public PostureTransition Transition;
    /// <summary>0..1 continuous progress through the active transition.</summary>
    public float Phase;
    /// <summary>+1 = left leg/arm leads half-kneeling &amp; roll; -1 = right side leads (0 defaults to +1).</summary>
    public float Mirror;
    /// <summary>When true, standing rises finish cleanly in a low athletic crouch instead of full upright stance.</summary>
    public bool EndInCrouch;
    /// <summary>When true during ProneToStand, pushes CoM backward directly ABOVE the already-planted legs (saving time!) and pivots 180° on both feet.</summary>
    public bool BackGetUp;
    /// <summary>Signed 180° turn direction (+1 left / -1 right) during a backward prone get-up.</summary>
    public float BackTurnSign;
    public ProceduralMotionConfigComponent? Config;

    // Measured skeleton metrics (m)
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float LegLength;
    public float TorsoLength;
    public float ArmLength;
    public float ShoulderHalfWidth;
}

/// <summary>Whole-body limb contact target with explicit mid-joint (elbow or knee) AND end-effector (hand or foot) grounding.</summary>
public readonly record struct RightingLimbTarget(
    Vector3 MidPosChar,
    Vector3 EndPosChar,
    Vector3 PoleDirChar,
    bool MidGrounded,
    bool EndGrounded,
    /// <summary>True when mid-joint (elbow or knee) is explicitly positioned on ground/thigh; false when solving end-effector with pole.</summary>
    bool ExplicitMidAndEnd);

/// <summary>
/// Purely procedural, zero-keyframe whole-body righting &amp; crawl-transition sample (VanSant 1988; Richter &amp; VanSant 1989).
/// Explicitly coordinates elbows, forearms, hands, knees, shins, feet, hips, lumbar/thoracic spine, and head!
/// </summary>
public struct ParametricRightingSample
{
    public bool Active;
    public float Phase;
    public float ClearanceHeight;

    // Pelvis / trunk orientation in character space (+X left, +Y up, +Z forward)
    public Vector3 HipPosChar;
    /// <summary>Longitudinal body roll applied BEFORE trunk pitch (0 = prone/upright, ±PI = supine with head staying at +Z and feet at -Z!).</summary>
    public float TrunkLongitudinalRollRad;
    public float TrunkPitchRad;
    public float TrunkYawRad;
    public float TrunkRollRad;

    // Articulated spine, chest, neck
    public float SpinePitchRad;
    public float SpineYawRad;
    public float SpineRollRad;
    public float ChestPitchRad;
    public float ChestYawRad;
    public float ChestRollRad;
    public float NeckPitchRad;
    public float NeckYawRad;
    public float NeckRollRad;

    public Vector3 HeadTargetChar;
    public RightingLimbTarget LeftArm;
    public RightingLimbTarget RightArm;
    public RightingLimbTarget LeftLeg;
    public RightingLimbTarget RightLeg;
}

/// <summary>
/// Unified whole-body biomechanics model for:
/// <list type="bullet">
/// <item><b>Prone &lt;-&gt; Stand/Crouch</b>: Prone (elbows+knees) -&gt; Elbow-to-Hand Press -&gt; Quadruped (hands+knees) -&gt;
/// Asymmetric Half-Kneeling (trail knee + lead foot + lead hand braced on thigh/knee) -&gt; Drive-Up.</item>
/// <item><b>Supine &lt;-&gt; Stand/Crouch</b>: Supine -&gt; Asymmetric Shoulder/Elbow Roll-to-Side -&gt; Elbow-to-Hand Half-Sit &amp; Knee Sweep -&gt;
/// Asymmetric Half-Kneeling -&gt; Drive-Up.</item>
/// <item><b>Prone &lt;-&gt; Supine Roll-Over</b>: Ground lateral shoulder/elbow/knee roll-over with chin-tucked head clearance.</item>
/// </list>
/// </summary>
public static class ParametricRightingModel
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

    private static float Segment(float p, float a, float b) => Smoother01((p - a) / MathF.Max(1e-4f, b - a));

    /// <summary>Evaluates the whole-body pose for any active <see cref="PostureTransition"/>.</summary>
    public static ParametricRightingSample Evaluate(in ParametricRightingInput input)
    {
        if (input.Transition == PostureTransition.None)
            return default;

        float p = Math.Clamp(float.IsFinite(input.Phase) ? input.Phase : 0f, 0f, 1f);
        float s = input.Mirror < 0f ? -1f : 1f; // +1: Left leg/hand leads; -1: Right side leads
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float crouchDrop = input.Config is { CrouchDropY: > 0.05f } cfg ? cfg.CrouchDropY : 0.43f;
        float endHipY = input.EndInCrouch ? MathF.Max(0.46f, hipY - crouchDrop) : hipY * 0.985f;

        return input.Transition switch
        {
            PostureTransition.ProneToStand => input.BackGetUp
                ? EvaluateProneBackGetUp(p, s, input.BackTurnSign >= 0f ? 1f : -1f, footY, hipX, hipY, shW, endHipY, input.EndInCrouch)
                : EvaluateProneToStand(p, s, footY, hipX, hipY, shW, endHipY, input.EndInCrouch),
            PostureTransition.StandToProne => EvaluateProneToStand(1f - p, s, footY, hipX, hipY, shW, endHipY, input.EndInCrouch, descending: true),
            PostureTransition.SupineToStand => EvaluateSupineToStand(p, s, footY, hipX, hipY, shW, endHipY, input.EndInCrouch),
            PostureTransition.StandToSupine => EvaluateSupineToStand(1f - p, s, footY, hipX, hipY, shW, endHipY, input.EndInCrouch, descending: true),
            PostureTransition.ProneToSupine => EvaluateProneSupineFlip(p, s, footY, hipX, shW),
            PostureTransition.SupineToProne => EvaluateProneSupineFlip(1f - p, -s, footY, hipX, shW),
            _ => default,
        };
    }

    /// <summary>Smooth clearance height (m) matching the body's real elevation during any transition.</summary>
    public static float EvaluateClearanceHeight(PostureTransition transition, float phase, bool endInCrouch)
    {
        float p = Math.Clamp(phase, 0f, 1f);
        float standH = endInCrouch ? 1.05f : 1.65f;
        return transition switch
        {
            PostureTransition.StandToProne or PostureTransition.StandToSupine => float.Lerp(standH, 0.45f, Smooth01(p)),
            PostureTransition.ProneToStand or PostureTransition.SupineToStand => float.Lerp(0.45f, standH, Smooth01(p)),
            PostureTransition.ProneToSupine or PostureTransition.SupineToProne => 0.45f + 0.14f * MathF.Sin(p * MathF.PI),
            _ => standH,
        };
    }

    // =========================================================================================================
    // 1. Prone <-> Stand/Crouch (Elbows+Knees -> Hand Press -> Quadruped -> Half-Kneeling w/ Thigh Brace -> Stand)
    // =========================================================================================================

    private static ParametricRightingSample EvaluateProneToStand(
        float p, float s, float footY, float hipX, float hipY, float shW, float endHipY, bool endCrouch, bool descending = false)
    {
        // Four smooth VanSant subphases:
        // K0 (0.00): Prone crawl rest on BOTH elbows & knees
        // K1 (0.26): Elbow-to-hand press-up (hands locked under shoulders, chest lifted, knees still back on ground)
        // K2 (0.54): Quadruped / hands-and-knees (hands locked, BOTH knees drawn forward & locked under hips!)
        // K3 (0.78): Asymmetric half-kneeling (trail knee + trail hand on floor, LEAD foot locked ahead, LEAD hand braced on lead thigh/knee!)
        // K4 (1.00): Upright stand (or athletic crouch if endCrouch)
        float t01 = Segment(p, 0.00f, 0.26f);
        float t12 = Segment(p, 0.26f, 0.54f);
        float t23 = Segment(p, 0.54f, 0.78f);
        float t34 = Segment(p, 0.78f, 1.00f);

        // Pelvis trajectory: low prone (0.165) -> press-up (0.24) -> quadruped (0.46) -> half-kneel (0.62) -> stand/crouch
        Vector3 hip0 = new(0f, 0.165f, 0f);
        Vector3 hip1 = new(0f, 0.23f, -0.04f);
        Vector3 hip2 = new(-s * 0.02f, 0.48f, -0.08f);
        Vector3 hip3 = new(-s * 0.045f, 0.62f, 0.03f);
        Vector3 hip4 = new(0f, endHipY, endCrouch ? -0.14f : 0f);
        Vector3 hip = Chain5(hip0, hip1, hip2, hip3, hip4, t01, t12, t23, t34);

        // Trunk orientation: +77° prone -> +58° press -> +68° quadruped -> +28° half-kneeling lean -> upright/crouch
        float pitch = Chain5(77f, 56f, 66f, 28f, endCrouch ? 5f : 0f, t01, t12, t23, t34) * Deg;
        float yaw = Chain5(0f, 0f, -s * 5f, -s * 14f, 0f, t01, t12, t23, t34) * Deg;
        float roll = Chain5(0f, 0f, -s * 3f, -s * 7f, 0f, t01, t12, t23, t34) * Deg;

        // Articulated lumbar spine, thoracic chest, and horizon-tracking neck
        float spPitch = Chain5(-5f, -14f, 8f, 18f, endCrouch ? 32f : 0f, t01, t12, t23, t34) * Deg;
        float chPitch = Chain5(-6f, -12f, 6f, 14f, endCrouch ? 22f : 0f, t01, t12, t23, t34) * Deg;
        float spYaw = Chain5(0f, 0f, 0f, s * 10f, 0f, t01, t12, t23, t34) * Deg;
        float neckPitch = Chain5(-52f, -34f, -44f, -24f, endCrouch ? -42f : 0f, t01, t12, t23, t34) * Deg;

        // --- LEGS (Lead side = +s, Trail side = -s) ---
        // Legs pull under the Center of Mass early (K2) so finishing into the Image-1 asymmetric half-kneel crouch
        // requires almost zero extra adjustment and bolting forward launches straight out of half-kneel!
        Vector3 leadKnee0 = new(s * 0.20f, 0.074f, -0.34f);
        Vector3 leadKnee1 = new(s * 0.19f, 0.074f, -0.22f);
        Vector3 leadKnee2 = new(s * 0.14f, 0.078f, 0.04f); // Drawn directly under CoM!
        Vector3 leadKnee3 = new(s * 0.15f, 0.43f, 0.28f);  // Raised bent knee over front foot!
        Vector3 leadKnee4 = new(s * hipX, endCrouch ? 0.44f : 0.50f, endCrouch ? 0.26f : 0.02f);

        Vector3 leadFoot0 = new(s * 0.15f, 0.058f, -0.68f);
        Vector3 leadFoot1 = new(s * 0.15f, 0.058f, -0.56f);
        Vector3 leadFoot2 = new(s * 0.15f, 0.064f, -0.30f);
        Vector3 leadFoot3 = new(s * 0.14f, footY, 0.24f);  // Matches Image-1 front crouch foot!
        Vector3 leadFoot4 = new(s * hipX, footY, endCrouch ? 0.24f : 0.04f);

        Vector3 leadKnee = Chain5(leadKnee0, leadKnee1, leadKnee2, leadKnee3, leadKnee4, t01, t12, t23, t34);
        Vector3 leadFoot = Chain5(leadFoot0, leadFoot1, leadFoot2, leadFoot3, leadFoot4, t01, t12, t23, t34);
        // Subtle swing clearance arc when lead foot steps forward from quadruped -> half-kneeling!
        float leadStepArc = MathF.Sin(t23 * MathF.PI) * (1f - t34);
        leadFoot.Y += 0.085f * leadStepArc;
        leadFoot.X += s * 0.07f * leadStepArc;
        bool leadKneeGrounded = p < 0.56f;
        bool leadFootGrounded = p >= 0.72f || p < 0.26f;
        bool leadExplicit = p < 0.58f;
        Vector3 leadKneePole = Vector3.Normalize(new Vector3(s * (leadExplicit ? 0.55f : 0.18f), 0.25f, 0.90f));

        // Trail leg: pulls cleanly under CoM in K2, stays near ground in half-kneeling (K3) -> matches Image-1 rear crouch foot when endCrouch!
        Vector3 trailKnee0 = new(-s * 0.20f, 0.074f, -0.34f);
        Vector3 trailKnee1 = new(-s * 0.19f, 0.074f, -0.22f);
        Vector3 trailKnee2 = new(-s * 0.14f, 0.078f, 0.02f); // Drawn under CoM!
        Vector3 trailKnee3 = new(-s * 0.14f, 0.105f, -0.06f); // Hovering right above floor!
        Vector3 trailKnee4 = new(-s * hipX, endCrouch ? 0.16f : 0.50f, endCrouch ? -0.04f : -0.01f);

        Vector3 trailFoot0 = new(-s * 0.15f, 0.058f, -0.68f);
        Vector3 trailFoot1 = new(-s * 0.15f, 0.058f, -0.56f);
        Vector3 trailFoot2 = new(-s * 0.15f, 0.064f, -0.30f);
        Vector3 trailFoot3 = new(-s * 0.14f, 0.072f, -0.34f); // Trail toes tucked ready to push off or hold crouch!
        Vector3 trailFoot4 = new(-s * hipX, footY, endCrouch ? -0.32f : -0.05f);

        Vector3 trailKnee = Chain5(trailKnee0, trailKnee1, trailKnee2, trailKnee3, trailKnee4, t01, t12, t23, t34);
        Vector3 trailFoot = Chain5(trailFoot0, trailFoot1, trailFoot2, trailFoot3, trailFoot4, t01, t12, t23, t34);
        float trailStepArc = MathF.Sin(t34 * MathF.PI);
        trailFoot.Y += 0.065f * trailStepArc;
        bool trailKneeGrounded = p < 0.80f;
        bool trailFootGrounded = p >= 0.86f || (p >= 0.54f && p < 0.80f);
        bool trailExplicit = p < 0.80f;
        Vector3 trailKneePole = Vector3.Normalize(new Vector3(-s * (trailExplicit ? 0.45f : 0.12f), 0.22f, 0.92f));

        // --- ARMS (Lead arm = +s, Trail arm = -s) ---
        // Lead arm: prone elbow+hand on floor -> hand press under shoulder -> quadruped straight arm -> BRACES ON LEAD KNEE/THIGH in half-kneeling -> relaxed stand/crouch!
        Vector3 leadElbow0 = new(s * 0.26f, 0.068f, 0.34f);
        Vector3 leadElbow1 = new(s * 0.28f, 0.24f, 0.18f);
        Vector3 leadElbow2 = new(s * 0.22f, 0.34f, 0.36f);
        Vector3 leadElbow3 = new(s * 0.32f, 0.68f, 0.26f);
        Vector3 leadElbow4 = new(s * (shW + 0.06f), endCrouch ? 0.78f : 1.12f, endCrouch ? 0.14f : -0.04f);

        Vector3 leadHand0 = new(s * 0.13f, 0.055f, 0.56f);
        Vector3 leadHand1 = new(s * 0.24f, 0.055f, 0.34f); // Hand planted flat pushing chest off floor!
        Vector3 leadHand2 = new(s * 0.20f, 0.055f, 0.42f); // Quadruped hand lock!
        Vector3 leadHand3 = new(s * 0.17f, 0.50f, 0.34f);  // VanSant hand-on-lead-knee/thigh push-off brace!
        Vector3 leadHand4 = new(s * (shW + 0.05f), endCrouch ? 0.82f : 0.86f, endCrouch ? 0.34f : 0.05f);

        Vector3 leadElbow = Chain5(leadElbow0, leadElbow1, leadElbow2, leadElbow3, leadElbow4, t01, t12, t23, t34);
        Vector3 leadHand = Chain5(leadHand0, leadHand1, leadHand2, leadHand3, leadHand4, t01, t12, t23, t34);
        bool leadElbowGrounded = p < 0.18f;
        bool leadHandGrounded = p < 0.56f;
        bool leadArmExplicit = p < 0.22f;
        Vector3 leadArmPole = Vector3.Normalize(new Vector3(s * 0.65f, -0.20f, -0.72f));

        // Trail arm: prone elbow+hand on floor -> hand press -> quadruped -> STAYS PLANTED ON FLOOR longer for tripod stability -> lifts cleanly on drive-up!
        Vector3 trailElbow0 = new(-s * 0.26f, 0.068f, 0.34f);
        Vector3 trailElbow1 = new(-s * 0.28f, 0.24f, 0.18f);
        Vector3 trailElbow2 = new(-s * 0.22f, 0.34f, 0.36f);
        Vector3 trailElbow3 = new(-s * 0.30f, 0.44f, 0.18f);
        Vector3 trailElbow4 = new(-s * (shW + 0.06f), endCrouch ? 0.78f : 1.12f, endCrouch ? 0.14f : -0.04f);

        Vector3 trailHand0 = new(-s * 0.13f, 0.055f, 0.56f);
        Vector3 trailHand1 = new(-s * 0.24f, 0.055f, 0.34f);
        Vector3 trailHand2 = new(-s * 0.20f, 0.055f, 0.42f);
        Vector3 trailHand3 = new(-s * 0.26f, 0.065f, 0.24f); // Tripod support hand pushing off floor!
        Vector3 trailHand4 = new(-s * (shW + 0.05f), endCrouch ? 0.82f : 0.86f, endCrouch ? 0.34f : 0.05f);

        Vector3 trailElbow = Chain5(trailElbow0, trailElbow1, trailElbow2, trailElbow3, trailElbow4, t01, t12, t23, t34);
        Vector3 trailHand = Chain5(trailHand0, trailHand1, trailHand2, trailHand3, trailHand4, t01, t12, t23, t34);
        bool trailElbowGrounded = p < 0.18f;
        bool trailHandGrounded = p < 0.76f;
        bool trailArmExplicit = p < 0.22f;
        Vector3 trailArmPole = Vector3.Normalize(new Vector3(-s * 0.65f, -0.20f, -0.72f));

        // Slight eccentric forward dive anticipation when going DOWN (StandToProne) so descent feels weighted, not reverse-video!
        if (descending)
        {
            float descMid = MathF.Sin(p * MathF.PI);
            pitch += 5f * Deg * descMid;
            hip.Z += 0.03f * descMid;
        }

        var leadArm = new RightingLimbTarget(leadElbow, leadHand, leadArmPole, leadElbowGrounded, leadHandGrounded, leadArmExplicit);
        var trailArm = new RightingLimbTarget(trailElbow, trailHand, trailArmPole, trailElbowGrounded, trailHandGrounded, trailArmExplicit);
        var leadLeg = new RightingLimbTarget(leadKnee, leadFoot, leadKneePole, leadKneeGrounded, leadFootGrounded, leadExplicit);
        var trailLeg = new RightingLimbTarget(trailKnee, trailFoot, trailKneePole, trailKneeGrounded, trailFootGrounded, trailExplicit);

        return new ParametricRightingSample
        {
            Active = true,
            Phase = descending ? 1f - p : p,
            ClearanceHeight = EvaluateClearanceHeight(descending ? PostureTransition.StandToProne : PostureTransition.ProneToStand, descending ? 1f - p : p, endCrouch),
            HipPosChar = hip,
            TrunkPitchRad = pitch,
            TrunkYawRad = yaw,
            TrunkRollRad = roll,
            SpinePitchRad = spPitch,
            SpineYawRad = spYaw,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            HeadTargetChar = hip + new Vector3(0f, MathF.Cos(pitch) * 0.66f, MathF.Sin(pitch) * 0.66f),
            LeftArm = s > 0f ? leadArm : trailArm,
            RightArm = s > 0f ? trailArm : leadArm,
            LeftLeg = s > 0f ? leadLeg : trailLeg,
            RightLeg = s > 0f ? trailLeg : leadLeg,
        };
    }

    // =========================================================================================================
    // 1B. Backward Prone Get-Up (FAST CoM-Over-Legs Push-Back -> Two-Foot 180° Pivot!)
    //     Saves time (~0.65x duration) because instead of dragging legs forward under the CoM, hands push arms & head
    //     straight BACKWARD moving the CoM directly ABOVE the already-planted legs while pivoting 180° on both feet!
    // =========================================================================================================

    private static ParametricRightingSample EvaluateProneBackGetUp(
        float p, float s, float turnSign, float footY, float hipX, float hipY, float shW, float endHipY, bool endCrouch)
    {
        float t01 = Segment(p, 0.00f, 0.34f);
        float t12 = Segment(p, 0.34f, 0.68f);
        float t23 = Segment(p, 0.68f, 1.00f);

        // CoM moves straight BACKWARD over the already-planted feet (no dragging legs forward underneath!)
        Vector3 hip0 = new(0f, 0.165f, 0f);
        Vector3 hip1 = new(0f, 0.44f, -0.22f);
        Vector3 hip2 = new(turnSign * 0.04f, MathF.Max(0.54f, endHipY * 0.86f), -0.10f);
        Vector3 hip3 = new(0f, endHipY, endCrouch ? -0.12f : 0f);
        Vector3 hip = Chain4(hip0, hip1, hip2, hip3, t01, t12, t23);

        float pitch = Chain4(83f, 50f, 22f, endCrouch ? 12f : 0f, t01, t12, t23) * Deg;
        float pivotLead = MathF.Sin(Math.Clamp((p - 0.24f) / 0.62f, 0f, 1f) * MathF.PI);
        float yaw = turnSign * 18f * pivotLead * Deg;
        float roll = -turnSign * 9f * pivotLead * Deg;

        float spPitch = Chain4(-2f, 16f, 18f, endCrouch ? 34f : 0f, t01, t12, t23) * Deg;
        float chPitch = Chain4(-2f, 10f, 12f, endCrouch ? 24f : 0f, t01, t12, t23) * Deg;
        float spYaw = turnSign * 22f * pivotLead * Deg;
        float chYaw = turnSign * 18f * pivotLead * Deg;
        float neckPitch = Chain4(-14f, -24f, -22f, endCrouch ? -40f : 0f, t01, t12, t23) * Deg;
        float neckYaw = turnSign * 28f * pivotLead * Deg;

        // Feet STAY planted on the ground while the root/CoM pushes back directly ABOVE them, then pivot 180° on BOTH feet!
        Vector3 footL0 = new( 0.15f, 0.062f, -0.64f);
        Vector3 footL1 = new( 0.15f, footY,  -0.36f); // CoM arrives directly over the already-planted feet!
        Vector3 footL2 = new( 0.14f, footY,  -0.04f); // Two-foot pivot as Yaw completes 180°!
        Vector3 footL3 = new( hipX,  footY,  endCrouch ? 0.24f : 0.04f);

        Vector3 footR0 = new(-0.15f, 0.062f, -0.64f);
        Vector3 footR1 = new(-0.15f, footY,  -0.36f);
        Vector3 footR2 = new(-0.14f, footY,  -0.20f);
        Vector3 footR3 = new(-hipX,  footY,  endCrouch ? -0.32f : -0.05f);

        Vector3 fL = Chain4(footL0, footL1, footL2, footL3, t01, t12, t23);
        Vector3 fR = Chain4(footR0, footR1, footR2, footR3, t01, t12, t23);
        float stepArc = MathF.Sin(t12 * MathF.PI);
        if (turnSign > 0f) fR.Y += 0.065f * stepArc;
        else fL.Y += 0.065f * stepArc;

        Vector3 legPoleL = Vector3.Normalize(new Vector3( 0.18f, 0.30f, 0.92f));
        Vector3 legPoleR = Vector3.Normalize(new Vector3(-0.18f, 0.30f, 0.92f));

        // Hands push forcefully BACKWARD toward hips to shove the CoM directly over the legs, then swing up for pivot balance!
        Vector3 handL0 = new( 0.13f, 0.055f, 0.50f);
        Vector3 handL1 = new( 0.24f, 0.058f, 0.04f);
        Vector3 handL2 = new( shW + 0.16f, 0.58f, 0.12f);
        Vector3 handL3 = new( shW + 0.04f, endCrouch ? 0.52f : 0.86f, endCrouch ? 0.22f : 0.05f);

        Vector3 handR0 = new(-0.13f, 0.055f, 0.50f);
        Vector3 handR1 = new(-0.24f, 0.058f, 0.04f);
        Vector3 handR2 = new(-(shW + 0.16f), 0.54f, -0.08f);
        Vector3 handR3 = new(-(shW + 0.04f), endCrouch ? 0.48f : 0.86f, endCrouch ? -0.06f : 0.05f);

        Vector3 hL = Chain4(handL0, handL1, handL2, handL3, t01, t12, t23);
        Vector3 hR = Chain4(handR0, handR1, handR2, handR3, t01, t12, t23);
        bool handsDown = p < 0.36f;

        var leftArm = new RightingLimbTarget(hL + new Vector3(0.08f, 0.16f, -0.14f), hL, Vector3.Normalize(new Vector3(0.65f, -0.25f, -0.72f)), false, handsDown, false);
        var rightArm = new RightingLimbTarget(hR + new Vector3(-0.08f, 0.16f, -0.14f), hR, Vector3.Normalize(new Vector3(-0.65f, -0.25f, -0.72f)), false, handsDown, false);
        var leftLeg = new RightingLimbTarget(fL + new Vector3(0.04f, 0.34f, 0.18f), fL, legPoleL, false, p < 0.78f && !(turnSign < 0f && stepArc > 0.35f), false);
        var rightLeg = new RightingLimbTarget(fR + new Vector3(-0.04f, 0.34f, 0.18f), fR, legPoleR, false, p < 0.78f && !(turnSign > 0f && stepArc > 0.35f), false);

        return new ParametricRightingSample
        {
            Active = true,
            Phase = p,
            ClearanceHeight = EvaluateClearanceHeight(PostureTransition.ProneToStand, p, endCrouch),
            HipPosChar = hip,
            TrunkPitchRad = pitch,
            TrunkYawRad = yaw,
            TrunkRollRad = roll,
            SpinePitchRad = spPitch,
            SpineYawRad = spYaw,
            ChestPitchRad = chPitch,
            ChestYawRad = chYaw,
            NeckPitchRad = neckPitch,
            NeckYawRad = neckYaw,
            HeadTargetChar = hip + new Vector3(0f, MathF.Cos(pitch) * 0.66f, MathF.Sin(pitch) * 0.66f),
            LeftArm = leftArm,
            RightArm = rightArm,
            LeftLeg = leftLeg,
            RightLeg = rightLeg,
        };
    }

    private static Vector3 Chain4(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t01, float t12, float t23)
    {
        Vector3 v = Vector3.Lerp(a, b, t01);
        v = Vector3.Lerp(v, c, t12);
        return Vector3.Lerp(v, d, t23);
    }

    private static float Chain4(float a, float b, float c, float d, float t01, float t12, float t23)
    {
        float v = float.Lerp(a, b, t01);
        v = float.Lerp(v, c, t12);
        return float.Lerp(v, d, t23);
    }

    // =========================================================================================================
    // 2. Supine <-> Stand/Crouch (Grounded Supine w/ Head at +Z -> Smooth Longitudinal Side-Roll -> Quadruped -> Half-Kneel -> Stand)
    //    CRITICAL: K0 matches ParametricCrawlModel.EvaluateBack (SpineRoll = ±PI, TrunkPitch = +86°, HEAD at +Z, FEET at -Z),
    //    rolling smoothly around the spine axis (SpineRoll: ±PI -> 0°) without EVER flipping head<->feet 180°!
    // =========================================================================================================

    private static ParametricRightingSample EvaluateSupineToStand(
        float p, float s, float footY, float hipX, float hipY, float shW, float endHipY, bool endCrouch, bool descending = false)
    {
        // K0 (0.00): Grounded supine rest (SpineRoll = s*PI, TrunkPitch = +86°, head at +Z, feet at -Z!)
        // K1 (0.28): Lateral shoulder/hip roll onto side (SpineRoll = s*92°, near elbow & far hand plant on floor; head STILL at +Z!)
        // K2 (0.54): Hands-and-knees quadruped facing +Z (SpineRoll = 0°, knees drawn under CoM!)
        // K3 (0.78): Asymmetric half-kneeling facing +Z (lead foot planted ahead, trail knee low, lead hand braced on thigh!)
        // K4 (1.00): Upright stand or crouch facing +Z (ZERO head<->feet flip!)
        float t01 = Segment(p, 0.00f, 0.28f);
        float t12 = Segment(p, 0.28f, 0.54f);
        float t23 = Segment(p, 0.54f, 0.78f);
        float t34 = Segment(p, 0.78f, 1.00f);

        Vector3 hip0 = new(0f, 0.130f, 0f);
        Vector3 hip1 = new(-s * 0.05f, 0.21f, -0.02f);
        Vector3 hip2 = new(-s * 0.04f, 0.46f, -0.06f);
        Vector3 hip3 = new(-s * 0.04f, 0.62f, 0.04f);
        Vector3 hip4 = new(0f, endHipY, endCrouch ? -0.14f : 0f);
        Vector3 hip = Chain5(hip0, hip1, hip2, hip3, hip4, t01, t12, t23, t34);

        // Smooth longitudinal roll from Supine (s*180°) -> Side (s*92°) -> Prone/Quadruped (0°): head ALWAYS stays at +Z!
        float spineRoll = Chain5(s * 180f, s * 92f, 0f, 0f, 0f, t01, t12, t23, t34) * Deg;
        float pitch = Chain5(86f, 80f, 66f, 28f, endCrouch ? 5f : 0f, t01, t12, t23, t34) * Deg;
        float roll = Chain5(0f, -s * 8f, -s * 4f, -s * 6f, 0f, t01, t12, t23, t34) * Deg;
        float yaw = Chain5(0f, -s * 10f, -s * 8f, -s * 12f, 0f, t01, t12, t23, t34) * Deg;

        // Negative X pitches shoulders/head UP off the ground when supine & prone; smoothly transitions to crouch flexion!
        float spPitch = Chain5(-4.5f, -4f, 8f, 18f, endCrouch ? 32f : 0f, t01, t12, t23, t34) * Deg;
        float chPitch = Chain5(-8.0f, -6f, 6f, 14f, endCrouch ? 22f : 0f, t01, t12, t23, t34) * Deg;
        float spRoll = Chain5(0f, s * 10f, 0f, 0f, 0f, t01, t12, t23, t34) * Deg;
        float neckPitch = Chain5(-26f, -22f, -40f, -22f, endCrouch ? -40f : 0f, t01, t12, t23, t34) * Deg;
        float neckYaw = Chain5(0f, -s * 12f, -s * 6f, 0f, 0f, t01, t12, t23, t34) * Deg;

        // --- ARMS (Remember: at K0 SpineRoll = s*PI puts +s anatomical shoulder at -s*X! Rotate limb anchors smoothly WITH spineRoll during K0->K2!) ---
        // Near/Trail arm (-s): starts grounded at +s*0.29 in K0 -> rolls under torso to -s*0.24 elbow/hand prop in K1 -> quadruped hand lock in K2 -> tripod in K3 -> stand/crouch!
        Vector3 nearElbow0 = new( s * 0.29f, 0.074f, 0.22f);
        Vector3 nearElbow1 = new(-s * 0.16f, 0.078f, 0.28f); // Elbow bearing weight during roll-over!
        Vector3 nearElbow2 = new(-s * 0.22f, 0.34f, 0.34f);
        Vector3 nearElbow3 = new(-s * 0.28f, 0.44f, 0.18f);
        Vector3 nearElbow4 = new(-s * (shW + 0.06f), endCrouch ? 0.78f : 1.12f, endCrouch ? 0.14f : -0.04f);

        Vector3 nearHand0 = new( s * 0.25f, 0.068f, -0.02f);
        Vector3 nearHand1 = new(-s * 0.22f, 0.060f, 0.32f);
        Vector3 nearHand2 = new(-s * 0.20f, 0.055f, 0.40f);
        Vector3 nearHand3 = new(-s * 0.26f, 0.065f, 0.24f);
        Vector3 nearHand4 = new(-s * (shW + 0.05f), endCrouch ? 0.82f : 0.86f, endCrouch ? 0.34f : 0.05f);

        Vector3 nearElbow = Chain5(nearElbow0, nearElbow1, nearElbow2, nearElbow3, nearElbow4, t01, t12, t23, t34);
        Vector3 nearHand = Chain5(nearHand0, nearHand1, nearHand2, nearHand3, nearHand4, t01, t12, t23, t34);
        bool nearElbowGrounded = p < 0.32f;
        bool nearHandGrounded = p < 0.76f;
        bool nearArmExplicit = p < 0.30f;
        Vector3 nearArmPole = Vector3.Normalize(new Vector3(-s * 0.65f, -0.25f, -0.72f));

        // Far/Lead arm (+s): starts grounded at -s*0.27 in K0 -> sweeps over chest planting hand to push roll in K1 -> quadruped hand lock in K2 -> braces on lead thigh in K3 -> stand/crouch!
        Vector3 farElbow0 = new(-s * 0.27f, 0.074f, 0.28f);
        Vector3 farElbow1 = new( s * 0.10f, 0.30f, 0.34f);
        Vector3 farElbow2 = new( s * 0.22f, 0.34f, 0.36f);
        Vector3 farElbow3 = new( s * 0.32f, 0.68f, 0.26f);
        Vector3 farElbow4 = new( s * (shW + 0.06f), endCrouch ? 0.78f : 1.12f, endCrouch ? 0.14f : -0.04f);

        Vector3 farHand0 = new(-s * 0.21f, 0.068f, 0.04f);
        Vector3 farHand1 = new( s * 0.16f, 0.060f, 0.42f);
        Vector3 farHand2 = new( s * 0.20f, 0.055f, 0.42f);
        Vector3 farHand3 = new( s * 0.17f, 0.50f, 0.34f);
        Vector3 farHand4 = new( s * (shW + 0.05f), endCrouch ? 0.82f : 0.86f, endCrouch ? 0.34f : 0.05f);

        Vector3 farElbow = Chain5(farElbow0, farElbow1, farElbow2, farElbow3, farElbow4, t01, t12, t23, t34);
        Vector3 farHand = Chain5(farHand0, farHand1, farHand2, farHand3, farHand4, t01, t12, t23, t34);
        bool farElbowGrounded = p < 0.12f;
        bool farHandGrounded = p < 0.12f || (p >= 0.24f && p < 0.58f);
        bool farArmExplicit = p < 0.12f;
        Vector3 farArmPole = Vector3.Normalize(new Vector3(s * 0.60f, -0.20f, -0.78f));

        // --- LEGS (K0 feet are at -Z matching Supine crawl! Roll smoothly with hips into quadruped K2 -> half-kneel K3 -> stand/crouch K4!) ---
        // Lead leg (+s): starts bent supine at -s*0.16 (anatomical +s under SpineRoll=PI) -> rolls over hip to +s knee -> steps forward to lead foot in half-kneeling!
        Vector3 leadKnee0 = new(-s * 0.19f, 0.38f, -0.26f);
        Vector3 leadKnee1 = new( s * 0.08f, 0.26f, -0.22f);
        Vector3 leadKnee2 = new( s * 0.15f, 0.078f, 0.02f);
        Vector3 leadKnee3 = new( s * 0.15f, 0.43f, 0.28f);
        Vector3 leadKnee4 = new( s * hipX, endCrouch ? 0.44f : 0.50f, endCrouch ? 0.24f : 0.02f);

        Vector3 leadFoot0 = new(-s * 0.16f, 0.072f, -0.46f);
        Vector3 leadFoot1 = new( s * 0.06f, 0.075f, -0.46f);
        Vector3 leadFoot2 = new( s * 0.15f, 0.064f, -0.32f);
        Vector3 leadFoot3 = new( s * 0.14f, footY, 0.24f);
        Vector3 leadFoot4 = new( s * hipX, footY, endCrouch ? 0.24f : 0.04f);

        Vector3 leadKnee = Chain5(leadKnee0, leadKnee1, leadKnee2, leadKnee3, leadKnee4, t01, t12, t23, t34);
        Vector3 leadFoot = Chain5(leadFoot0, leadFoot1, leadFoot2, leadFoot3, leadFoot4, t01, t12, t23, t34);
        float leadStepArc = MathF.Sin(t23 * MathF.PI) * (1f - t34);
        leadFoot.Y += 0.085f * leadStepArc;
        leadFoot.X += s * 0.06f * leadStepArc;
        bool leadKneeGrounded = p >= 0.42f && p < 0.58f;
        bool leadFootGrounded = p < 0.26f || p >= 0.72f;
        bool leadExplicit = p >= 0.42f && p < 0.58f;
        Vector3 leadKneePole = Vector3.Normalize(new Vector3(s * float.Lerp(-0.22f, 0.22f, t12), float.Lerp(0.92f, 0.25f, t12), float.Lerp(-0.14f, 0.92f, t12)));

        // Trail leg (-s): starts relaxed supine at +s*0.23 -> rolls onto floor knee in K1/K2 -> stays as trail knee in half-kneel K3 -> stands/crouches!
        Vector3 trailKnee0 = new( s * 0.27f, 0.21f, -0.36f);
        Vector3 trailKnee1 = new(-s * 0.14f, 0.10f, -0.28f);
        Vector3 trailKnee2 = new(-s * 0.14f, 0.078f, -0.02f);
        Vector3 trailKnee3 = new(-s * 0.14f, 0.105f, -0.06f);
        Vector3 trailKnee4 = new(-s * hipX, endCrouch ? 0.16f : 0.50f, endCrouch ? -0.04f : -0.01f);

        Vector3 trailFoot0 = new( s * 0.23f, 0.072f, -0.68f);
        Vector3 trailFoot1 = new(-s * 0.14f, 0.068f, -0.60f);
        Vector3 trailFoot2 = new(-s * 0.15f, 0.064f, -0.34f);
        Vector3 trailFoot3 = new(-s * 0.14f, 0.072f, -0.34f);
        Vector3 trailFoot4 = new(-s * hipX, footY, endCrouch ? -0.32f : -0.05f);

        Vector3 trailKnee = Chain5(trailKnee0, trailKnee1, trailKnee2, trailKnee3, trailKnee4, t01, t12, t23, t34);
        Vector3 trailFoot = Chain5(trailFoot0, trailFoot1, trailFoot2, trailFoot3, trailFoot4, t01, t12, t23, t34);
        trailFoot.Y += 0.065f * MathF.Sin(t34 * MathF.PI);
        bool trailKneeGrounded = p >= 0.28f && p < 0.80f;
        bool trailFootGrounded = p < 0.24f || p >= 0.86f;
        bool trailExplicit = p >= 0.30f && p < 0.80f;
        Vector3 trailKneePole = Vector3.Normalize(new Vector3(-s * float.Lerp(-0.40f, 0.25f, t12), float.Lerp(0.84f, 0.22f, t12), float.Lerp(-0.14f, 0.90f, t12)));

        if (descending)
        {
            float descMid = MathF.Sin(p * MathF.PI);
            hip.Z -= 0.03f * descMid;
        }

        var leadArm = new RightingLimbTarget(farElbow, farHand, farArmPole, farElbowGrounded, farHandGrounded, farArmExplicit);
        var trailArm = new RightingLimbTarget(nearElbow, nearHand, nearArmPole, nearElbowGrounded, nearHandGrounded, nearArmExplicit);
        var leadLeg = new RightingLimbTarget(leadKnee, leadFoot, leadKneePole, leadKneeGrounded, leadFootGrounded, leadExplicit);
        var trailLeg = new RightingLimbTarget(trailKnee, trailFoot, trailKneePole, trailKneeGrounded, trailFootGrounded, trailExplicit);

        return new ParametricRightingSample
        {
            Active = true,
            Phase = descending ? 1f - p : p,
            ClearanceHeight = EvaluateClearanceHeight(descending ? PostureTransition.StandToSupine : PostureTransition.SupineToStand, descending ? 1f - p : p, endCrouch),
            HipPosChar = hip,
            TrunkLongitudinalRollRad = spineRoll,
            TrunkPitchRad = pitch,
            TrunkYawRad = yaw,
            TrunkRollRad = roll,
            SpinePitchRad = spPitch,
            SpineRollRad = spRoll,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            NeckYawRad = neckYaw,
            HeadTargetChar = hip + new Vector3(0f, MathF.Cos(pitch) * 0.66f, MathF.Sin(pitch) * 0.66f),
            LeftArm = s > 0f ? leadArm : trailArm,
            RightArm = s > 0f ? trailArm : leadArm,
            LeftLeg = s > 0f ? leadLeg : trailLeg,
            RightLeg = s > 0f ? trailLeg : leadLeg,
        };
    }

    // =========================================================================================================
    // 3. Prone <-> Supine Ground Shoulder/Elbow/Knee Roll-Over
    // =========================================================================================================

    private static ParametricRightingSample EvaluateProneSupineFlip(float p, float s, float footY, float hipX, float shW)
    {
        // Smooth 3-stage ground roll over shoulder/elbow (+s side pushes, -s shoulder/elbow supports):
        // 0.0: Prone elbows+knees -> 0.5: Side-lying pushed by push-hand & push-knee -> 1.0: Supine rear elbows + bent-knee heels!
        float t01 = Segment(p, 0.0f, 0.50f);
        float t12 = Segment(p, 0.50f, 1.0f);
        float mid = MathF.Sin(p * MathF.PI);

        Vector3 hip = new(-s * 0.06f * mid, 0.168f + 0.055f * mid, 0f);
        float pitch = Chain3(77f, 12f, -62f, t01, t12) * Deg;
        float roll = s * 86f * mid * Deg;
        float yaw = -s * 18f * mid * Deg;
        float spPitch = Chain3(-5f, 8f, 12f, t01, t12) * Deg;
        float chPitch = Chain3(-6f, 8f, 10f, t01, t12) * Deg;
        float neckPitch = Chain3(-52f, 22f, 36f, t01, t12) * Deg; // Chin tucks cleanly during roll!
        float neckYaw = -s * 24f * mid * Deg;

        // Push arm (+s): plants hand & pushes torso over -> settles to supine rear elbow
        Vector3 pushElbow = Chain3V(new(s * 0.26f, 0.068f, 0.34f), new(s * 0.24f, 0.30f, 0.12f), new(s * 0.27f, 0.068f, -0.34f), t01, t12);
        Vector3 pushHand = Chain3V(new(s * 0.13f, 0.055f, 0.56f), new(s * 0.14f, 0.060f, 0.26f), new(s * 0.30f, 0.055f, -0.10f), t01, t12);

        // Support arm (-s): stays tucked near elbow/shoulder rolling onto ground -> rear elbow prop
        Vector3 supElbow = Chain3V(new(-s * 0.26f, 0.068f, 0.34f), new(-s * 0.32f, 0.072f, 0.02f), new(-s * 0.27f, 0.068f, -0.34f), t01, t12);
        Vector3 supHand = Chain3V(new(-s * 0.13f, 0.055f, 0.56f), new(-s * 0.28f, 0.062f, 0.22f), new(-s * 0.30f, 0.055f, -0.10f), t01, t12);

        // Push leg (+s): bends knee & plants foot to push hips over -> elevated bent supine leg
        Vector3 pushKnee = Chain3V(new(s * 0.22f, 0.074f, -0.34f), new(s * 0.24f, 0.34f, 0.08f), new(s * 0.22f, 0.42f, 0.26f), t01, t12);
        Vector3 pushFoot = Chain3V(new(s * 0.16f, 0.058f, -0.68f), new(s * 0.22f, 0.072f, 0.02f), new(s * 0.19f, 0.072f, 0.48f), t01, t12);

        // Support leg (-s): rolls along outer hip/knee -> settles onto elevated bent supine leg
        Vector3 supKnee = Chain3V(new(-s * 0.22f, 0.074f, -0.34f), new(-s * 0.22f, 0.14f, -0.06f), new(-s * 0.22f, 0.42f, 0.26f), t01, t12);
        Vector3 supFoot = Chain3V(new(-s * 0.16f, 0.058f, -0.68f), new(-s * 0.24f, 0.070f, -0.22f), new(-s * 0.19f, 0.072f, 0.48f), t01, t12);

        var pushArm = new RightingLimbTarget(pushElbow, pushHand, Vector3.Normalize(new(s * 0.70f, 0.15f, -0.65f)), p < 0.20f || p > 0.78f, true, true);
        var supArm = new RightingLimbTarget(supElbow, supHand, Vector3.Normalize(new(-s * 0.70f, -0.25f, -0.65f)), true, true, true);
        var pushLeg = new RightingLimbTarget(pushKnee, pushFoot, Vector3.Normalize(new(s * 0.40f, 0.85f, 0.30f)), p < 0.25f, true, p < 0.45f);
        var supLeg = new RightingLimbTarget(supKnee, supFoot, Vector3.Normalize(new(-s * 0.40f, 0.85f, 0.30f)), p < 0.65f, true, p < 0.55f);

        return new ParametricRightingSample
        {
            Active = true,
            Phase = p,
            ClearanceHeight = EvaluateClearanceHeight(PostureTransition.ProneToSupine, p, false),
            HipPosChar = hip,
            TrunkPitchRad = pitch,
            TrunkYawRad = yaw,
            TrunkRollRad = roll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            NeckYawRad = neckYaw,
            HeadTargetChar = hip + new Vector3(0f, MathF.Cos(pitch) * 0.66f, MathF.Sin(pitch) * 0.66f),
            LeftArm = s > 0f ? pushArm : supArm,
            RightArm = s > 0f ? supArm : pushArm,
            LeftLeg = s > 0f ? pushLeg : supLeg,
            RightLeg = s > 0f ? supLeg : pushLeg,
        };
    }

    private static float Chain3(float a, float b, float c, float t01, float t12) =>
        float.Lerp(float.Lerp(a, b, t01), c, t12);

    private static Vector3 Chain3V(Vector3 a, Vector3 b, Vector3 c, float t01, float t12) =>
        Vector3.Lerp(Vector3.Lerp(a, b, t01), c, t12);

    private static float Chain5(float a, float b, float c, float d, float e, float t01, float t12, float t23, float t34) =>
        float.Lerp(float.Lerp(float.Lerp(float.Lerp(a, b, t01), c, t12), d, t23), e, t34);

    private static Vector3 Chain5(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 e, float t01, float t12, float t23, float t34) =>
        Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(a, b, t01), c, t12), d, t23), e, t34);
}

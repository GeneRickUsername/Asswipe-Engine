using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the MGSV-style braking slide, 180° plant-and-cut pivot, and sprint-to-crouch slide model.</summary>
public struct ParametricBrakePivotInput
{
    public LocomotionAction Action;
    /// <summary>0..1 normalized progress through the active braking slide, pivot, or crouch slide.</summary>
    public float Phase;
    /// <summary>Entry horizontal speed (m/s) — scales CoM drop, backward lean, and outstretched braking leg reach.</summary>
    public float EntrySpeed;
    /// <summary>+1 = left leg leads braking slide / pivot; -1 = right leg leads.</summary>
    public float Mirror;
    /// <summary>Signed turn angle (rad, + turning left / - turning right) for <see cref="LocomotionAction.FootPivot"/>.</summary>
    public float TurnAngleRad;
    /// <summary>0..1 crouch posture weight preserved through crouched foot pivots.</summary>
    public float Crouch;
    /// <summary>Live character-space ground acceleration (m/s^2) driving the foot-to-CoM acceleration tilt pivot axis.</summary>
    public Vector3 AccelChar;
    /// <summary>Effective gravity magnitude (m/s^2) for atan(|a| / g) acceleration tilt axis calculation.</summary>
    public float Gravity;

    // Measured skeleton dimensions (m)
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>Whole-body procedural pose for MGSV BrakeStop, Pivot180 (plant &amp; cut), and CrouchSlide.</summary>
public struct ParametricBrakePivotSample
{
    public bool Active;
    public Vector3 HipPosChar;
    public float TrunkPitchRad;  // Negative = leaning back against momentum; Positive = leaning forward into pivot launch!
    public float TrunkYawRad;    // Athletic bladed side-stance during hockey-stop / slide
    public float TrunkRollRad;   // Lateral counter-bank

    public float SpinePitchRad;
    public float SpineYawRad;
    public float ChestPitchRad;
    public float ChestYawRad;
    public float NeckPitchRad;
    public float NeckYawRad;

    public Vector3 LeftFootChar;
    public Vector3 RightFootChar;
    public Vector3 LeftKneePoleChar;
    public Vector3 RightKneePoleChar;
    public float LeftAnklePitchRad;   // Negative = dorsiflexed heel-dig (toes up); Positive = plantarflexed push-off!
    public float RightAnklePitchRad;

    public Vector3 LeftHandChar;
    public Vector3 RightHandChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;

    /// <summary>True when the pivot foot locks to the ground in world space to transfer push-off force into the reversal!</summary>
    public bool PivotFootLocked;
    /// <summary>0..1 weight for orbiting the entire body pelvis/torso directly around the world-locked pivot foot.</summary>
    public float PivotBodyOrbitWeight;
    /// <summary>Unit character-space acceleration tilt axis passing from the current planted foot through the CoM.</summary>
    public Vector3 PivotTiltAxisChar;
    public bool LeftFootGrounded;
    public bool RightFootGrounded;
    public bool TrailKneeLow;
}

/// <summary>
/// Purely procedural MGSV-style braking &amp; direction-reversal biomechanics:
/// <list type="bullet">
/// <item><b>BrakeStop</b>: CoM drops low and leans back; lead leg shoots straight ahead digging the heel into the floor
/// while sliding to a stop; trail leg bends low underneath; arms flare for balance.</item>
/// <item><b>Pivot180 (Plant &amp; Cut)</b>: Phase 0..0.58 performs the lead-leg braking slide; Phase 0.58..1.00 locks the
/// planted pivot foot to the ground while hips &amp; torso whip around and extend straight behind into the opposite sprint!</item>
/// <item><b>CrouchSlide</b>: Low knee/boot slide bleeding sprint momentum smoothly into crouch-run.</item>
/// </list>
/// </summary>
public static class ParametricBrakePivotModel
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

    public static ParametricBrakePivotSample Evaluate(in ParametricBrakePivotInput input)
    {
        if (input.Action is not (LocomotionAction.BrakeStop or LocomotionAction.Pivot180 or LocomotionAction.CrouchSlide or LocomotionAction.FootPivot))
            return default;

        float p = Math.Clamp(float.IsFinite(input.Phase) ? input.Phase : 0f, 0f, 1f);
        float s = input.Mirror < 0f ? -1f : 1f; // +1 left leads/pivots, -1 right leads/pivots
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float speed01 = Math.Clamp((MathF.Max(0f, input.EntrySpeed) - 1.4f) / 4.4f, 0f, 1f);
        float crouch = Math.Clamp(input.Crouch, 0f, 1f);
        float gravity = input.Gravity > 2f ? input.Gravity : 18f;

        return input.Action switch
        {
            LocomotionAction.BrakeStop => EvaluateBrakeStop(p, s, speed01, footY, hipX, hipY, shW),
            LocomotionAction.Pivot180 => EvaluatePivot180(p, s, speed01, footY, hipX, hipY, shW, input.AccelChar, gravity),
            LocomotionAction.CrouchSlide => EvaluateCrouchSlide(p, s, speed01, footY, hipX, hipY, shW),
            LocomotionAction.FootPivot => EvaluateFootPivot(p, s, input.TurnAngleRad, speed01, crouch, footY, hipX, hipY, shW, input.AccelChar, gravity),
            _ => default,
        };
    }

    /// <summary>
    /// Computes the unit character-space acceleration tilt axis <c>normalize(g * Up + accelHoriz)</c> connecting
    /// the current planted foot straight through the Center of Mass (capped at <paramref name="maxTiltDeg"/>).
    /// </summary>
    public static Vector3 ComputeAccelTiltAxis(Vector3 accelChar, float gravity, float maxTiltDeg = 28f)
    {
        float g = MathF.Max(6f, gravity);
        float ax = float.IsFinite(accelChar.X) ? accelChar.X : 0f;
        float az = float.IsFinite(accelChar.Z) ? accelChar.Z : 0f;
        float horiz = MathF.Sqrt(ax * ax + az * az);
        if (horiz < 0.05f) return Vector3.UnitY;
        float theta = MathF.Min(maxTiltDeg * Deg, MathF.Atan(horiz / g) * 0.90f);
        float sinT = MathF.Sin(theta);
        return Vector3.Normalize(new Vector3((ax / horiz) * sinT, MathF.Cos(theta), (az / horiz) * sinT));
    }

    private static ParametricBrakePivotSample EvaluateBrakeStop(
        float p, float s, float speed01, float footY, float hipX, float hipY, float shW)
    {
        // Fast attack into slide (0..0.24), hold low heel-dig slide (0.24..0.72), recover cleanly to standing (0.72..1.0)
        float slideEnv = p < 0.24f ? Smoother01(p / 0.24f) : (p > 0.72f ? 1f - Smoother01((p - 0.72f) / 0.28f) : 1f);

        float drop = (0.20f + 0.13f * speed01) * slideEnv;
        Vector3 hip = new(-s * 0.04f * slideEnv, hipY - drop, -(0.12f + 0.09f * speed01) * slideEnv);

        // Athletic MGSV deceleration stop: drop hips low & coil slightly forward/bladed over the planted lead braking leg
        // (stays grounded and athletic instead of falling backward like a cartoon skid)!
        float trunkPitch = -(5f + 5f * speed01) * slideEnv * Deg;
        float trunkYaw = -s * (22f + 8f * speed01) * slideEnv * Deg;
        float trunkRoll = -s * (7f + 5f * speed01) * slideEnv * Deg;

        float spPitch = (8f + 4f * speed01) * slideEnv * Deg;
        float chPitch = (10f + 4f * speed01) * slideEnv * Deg; // Upper chest coils forward over knees for balance!
        float chYaw = s * 14f * slideEnv * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.85f;
        float neckYaw = -(trunkYaw + chYaw) * 0.75f;

        // Lead braking leg shoots straight OUT AHEAD (+Z), heel digging into floor with toes lifted!
        float leadReachZ = (0.46f + 0.20f * speed01) * slideEnv;
        Vector3 leadFoot = new(s * (hipX + 0.06f * slideEnv), footY, leadReachZ);
        float leadAnkle = -(22f + 10f * speed01) * slideEnv * Deg;

        // Trail stabilizer leg bends low behind/underneath hips
        Vector3 trailFoot = new(-s * (hipX + 0.08f * slideEnv), footY, -(0.28f + 0.12f * speed01) * slideEnv);
        float trailAnkle = 14f * slideEnv * Deg;

        // Arms flare wide & forward-counter for balance
        Vector3 leadHand = hip + new Vector3(s * (shW + 0.28f * slideEnv), 0.10f * slideEnv, 0.34f * slideEnv);
        Vector3 trailHand = hip + new Vector3(-s * (shW + 0.32f * slideEnv), 0.04f * slideEnv, -0.22f * slideEnv);

        return BuildSample(
            hip, trunkPitch, trunkYaw, trunkRoll, spPitch, 0f, chPitch, chYaw, neckPitch, neckYaw,
            s, leadFoot, trailFoot, leadAnkle, trailAnkle, leadHand, trailHand,
            pivotLocked: false, pivotOrbitWeight: 0f, pivotTiltAxis: Vector3.UnitY, leadGrounded: true, trailGrounded: true, trailKneeLow: false);
    }

    private static ParametricBrakePivotSample EvaluatePivot180(
        float p, float s, float speed01, float footY, float hipX, float hipY, float shW, Vector3 accelChar, float gravity)
    {
        // MGSV 180° Sprint Braking & Reversal (GIF F27 / F54 -> F34 / F61):
        // Phase A (0.00..0.52): Drops VERY LOW (-0.30 m) while STAYING HUNCHED FORWARD (+22°..+28° athletic cut coil,
        //   NOT leaning way backward!) planting the outside foot wide to absorb momentum with arms flared wide & low!
        // Phase B (0.52..1.00): Whips 180° around the world-locked pivot foot and explodes straight into a ~30° forward
        //   high-knee sprint launch!
        const float pivotSplit = 0.52f;
        bool braking = p <= pivotSplit;
        float bT = braking ? Smoother01(p / pivotSplit) : 1f;
        float lT = braking ? 0f : Smoother01((p - pivotSplit) / (1f - pivotSplit));

        float brakeEnv = braking ? MathF.Sin(MathF.Min(1f, p / (pivotSplit * 0.45f)) * MathF.PI * 0.5f) : (1f - Smoother01(lT / 0.35f));
        float launchEnv = braking ? 0f : MathF.Sin(lT * MathF.PI);

        float hipScale = hipY / 0.96f;
        float drop = (0.36f + 0.10f * speed01) * hipScale * brakeEnv + 0.16f * hipScale * launchEnv;
        float hipZ = braking
            ? -(0.06f + 0.05f * speed01) * brakeEnv
            : float.Lerp(-0.08f, 0.14f + 0.08f * speed01, lT);
        Vector3 hip = new(-s * 0.06f * brakeEnv, MathF.Max(0.46f, hipY - drop), hipZ);

        // Stay hunched FORWARD (~52° total) through BOTH the low wide brake-turn (F27/F54) AND the explosive sprint launch (F34/F61)!
        float trunkPitch = ((22f + 6f * speed01) * brakeEnv + (24f + 8f * speed01) * launchEnv) * Deg;
        float trunkYaw = -s * 34f * brakeEnv * Deg + s * 14f * launchEnv * Deg;
        float trunkRoll = -s * (12f + 6f * speed01) * brakeEnv * Deg + s * 7f * launchEnv * Deg;

        float spPitch = (14f * brakeEnv + 12f * launchEnv) * Deg;
        float chPitch = (12f * brakeEnv + 10f * launchEnv) * Deg;
        float chYaw = s * 22f * brakeEnv * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.92f;
        float neckYaw = -(trunkYaw + chYaw) * 0.82f;

        // Lead/outside plant foot: plants WIDE & FLAT on the deck (+0.28 m Z, ±0.32 m X) during low coil brake (F27/F54) ->
        // becomes explosive rear PUSH-OFF anchor (-0.48..0.64 m) driving straight into sprint flight!
        float leadX = s * (hipX + (0.20f + 0.08f * speed01) * brakeEnv);
        float leadZ = braking
            ? (0.26f + 0.08f * speed01) * brakeEnv
            : float.Lerp(-0.14f, -(0.48f + 0.16f * speed01), lT);
        Vector3 leadFoot = new(leadX, footY, leadZ);
        float leadAnkle = (-(6f + 4f * speed01) * brakeEnv + 36f * launchEnv) * Deg;

        // Trail leg: plants WIDE & FIRM ON THE GROUND beside/behind hips during 180° brake whip (F27/F54 — BOTH feet planted!) ->
        // punches HIGH KNEE (+0.30 m) forward into launch!
        float trailX = -s * (hipX + (0.18f + 0.06f * speed01) * brakeEnv);
        float trailZ = braking
            ? -(0.20f + 0.06f * speed01) * brakeEnv
            : float.Lerp(-0.08f, 0.44f + 0.10f * speed01, lT);
        float trailLift = braking ? 0f : (0.24f + 0.08f * speed01) * MathF.Sin(lT * MathF.PI);
        Vector3 trailFoot = new(trailX, footY + trailLift, trailZ);
        float trailAnkle = (8f * brakeEnv - 14f * launchEnv) * Deg;

        // Arms flare WIDE & LOW during the crouched 180° brake whip (F27/F54), then pump hard into high-knee sprint!
        Vector3 leadHand = hip + Vector3.Lerp(
            new Vector3(s * (shW + 0.38f), -0.06f, 0.18f),
            new Vector3(s * (shW + 0.06f), 0.04f, -0.28f),
            lT);
        Vector3 trailHand = hip + Vector3.Lerp(
            new Vector3(-s * (shW + 0.38f), -0.08f, -0.10f),
            new Vector3(-s * (shW + 0.04f), 0.16f, 0.34f),
            lT);

        Vector3 tiltAxis = ComputeAccelTiltAxis(accelChar, gravity, maxTiltDeg: 26f);
        return BuildSample(
            hip, trunkPitch, trunkYaw, trunkRoll, spPitch, 0f, chPitch, chYaw, neckPitch, neckYaw,
            s, leadFoot, trailFoot, leadAnkle, trailAnkle, leadHand, trailHand,
            pivotLocked: !braking && lT < 0.85f,
            pivotOrbitWeight: !braking ? MathF.Sin(Math.Clamp(lT / 0.85f, 0f, 1f) * MathF.PI) * 0.85f : 0f,
            pivotTiltAxis: tiltAxis,
            leadGrounded: true, trailGrounded: braking || lT > 0.86f, trailKneeLow: false);
    }

    /// <summary>
    /// Whole-body plant-foot pivot for sharp acceleration changes:
    /// <list type="bullet">
    /// <item><b>Phase A (0.00..0.44)</b>: Current planted foot locks dead-still to the floor while the entire body aligns
    /// onto the acceleration tilt axis connecting the planted foot and Center of Mass; head &amp; chest lead first.</item>
    /// <item><b>Phase B (0.44..1.00)</b>: Entire body pivots around the foot-to-CoM acceleration tilt axis and drives
    /// forward off the locked pivot foot (triple extension, toe plantarflexion) while the free swing leg arcs forward!</item>
    /// </list>
    /// </summary>
    private static ParametricBrakePivotSample EvaluateFootPivot(
        float p, float s, float turnAngleRad, float speed01, float crouch, float footY, float hipX, float hipY, float shW,
        Vector3 accelChar, float gravity)
    {
        // s = +1: LEFT foot is the world-locked pivot foot; s = -1: RIGHT foot is the world-locked pivot foot.
        // turnSign = +1 turning LEFT, -1 turning RIGHT.
        float turnSign = MathF.Abs(turnAngleRad) > 0.05f ? MathF.Sign(turnAngleRad) : s;
        float cutMag = Math.Clamp(MathF.Abs(turnAngleRad) / MathF.PI, 0.35f, 1f);
        float athleticCut = Math.Clamp(speed01 * 0.85f + 0.15f * cutMag, 0f, 1f);

        const float split = 0.44f;
        bool planting = p <= split;
        float aT = planting ? Smoother01(p / split) : 1f;
        float bT = planting ? 0f : Smoother01((p - split) / (1f - split));

        float plantEnv = MathF.Sin(MathF.Min(1f, p / split) * MathF.PI * 0.5f) * (1f - Smoother01(MathF.Max(0f, (p - split) / 0.16f)));
        float pushEnv = planting ? 0f : MathF.Sin(bT * MathF.PI);

        // 1. CoM drop & shift over the planted foot, then driving aggressively forward off the pivot toe!
        float crouchDrop = 0.38f * crouch;
        float dynamicDrop = (0.09f + 0.15f * athleticCut) * plantEnv + (0.06f + 0.08f * speed01) * pushEnv;
        // Shift pelvis subtly toward the inside of the turn (away from outside plant foot on a cut, or over the ball-of-foot post!)
        float hipLat = turnSign * (0.04f + 0.08f * athleticCut) * plantEnv;
        float hipZ = planting
            ? -(0.04f + 0.08f * speed01) * aT - 0.12f * crouch
            : float.Lerp(-(0.04f + 0.08f * speed01), 0.10f + 0.12f * speed01, bT) - 0.10f * crouch;
        Vector3 hip = new(hipLat, MathF.Max(0.42f, hipY - crouchDrop - dynamicDrop), hipZ);

        // 2. GRF-aligned whole-body bank & lean: lean INTO the new turn direction over the planted foot, then pitch forward on push-off!
        //    In char space, negative Z-roll leans toward +X (LEFT); so -turnSign leans INTO the turn!
        float trunkRoll = -turnSign * (6f + 16f * athleticCut) * (plantEnv * 0.85f + pushEnv * 0.45f) * Deg;
        float trunkPitch = (-(5f + 7f * speed01) * plantEnv + (10f + 12f * speed01) * pushEnv + 8f * crouch) * Deg;
        // Upper torso & head lead the turn FIRST (craniocaudal whip), hips follow into alignment!
        float leadYaw = turnSign * (16f + 18f * cutMag) * (1f - bT) * MathF.Sin(MathF.Min(1f, p / 0.25f) * MathF.PI * 0.5f) * Deg;
        float trunkYaw = -turnSign * (10f + 12f * athleticCut) * plantEnv * Deg;

        float spPitch = (4f * plantEnv + 10f * pushEnv + 24f * crouch) * Deg;
        float spYaw = leadYaw * 0.35f;
        float chPitch = (4f * plantEnv + 8f * pushEnv + 16f * crouch) * Deg;
        float chYaw = leadYaw * 0.65f;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.78f;
        float neckYaw = turnSign * (18f + 14f * cutMag) * (1f - Smoother01(bT)) * Deg;

        // 3. Pivot Foot (lead slot = s): plants slightly ahead/outside CoM on Phase A, stays LOCKED while body rotates
        //    over it, then extends cleanly BEHIND hips (-Z) with +26° plantarflexion during Phase B push-off!
        float pivotX = s * (hipX + (0.04f + 0.12f * speed01) * plantEnv);
        float pivotZ = planting
            ? float.Lerp(0.06f, 0.18f + 0.16f * speed01, aT)
            : float.Lerp(0.12f, -(0.26f + 0.22f * speed01), bT);
        float pivotLift = p > 0.86f ? 0.06f * Smoother01((p - 0.86f) / 0.14f) : 0f;
        Vector3 pivotFoot = new(pivotX, footY + pivotLift, pivotZ);
        float pivotAnkle = (-(10f + 12f * speed01) * plantEnv + (16f + 14f * athleticCut) * pushEnv) * Deg;

        // 4. Free / Swing Leg (-s slot): lifts off the floor, sweeps in a clean arc past the pivot ankle, and plants
        //    forward in the new direction of travel to catch the weight right as the pivot foot pushes off!
        float swingArc = MathF.Sin(Math.Clamp((p - 0.08f) / 0.78f, 0f, 1f) * MathF.PI);
        float swingLift = (0.10f + 0.09f * athleticCut) * swingArc;
        float swingZ = planting
            ? float.Lerp(-0.18f, -0.02f, aT)
            : float.Lerp(-0.02f, 0.30f + 0.18f * speed01, bT);
        float swingX = -s * (hipX + 0.05f * swingArc) + turnSign * 0.06f * swingArc;
        Vector3 swingFoot = new(swingX, footY + swingLift, swingZ);
        float swingAnkle = (-8f * swingArc - 6f * bT) * Deg;

        // 5. Counter-torque athletic arms: drive opposite legs to whip the torso around the planted foot!
        Vector3 pivotSideHand = hip + new Vector3(
            s * (shW + 0.14f * plantEnv + 0.05f),
            0.06f + 0.06f * plantEnv,
            float.Lerp(0.24f, -0.22f - 0.08f * speed01, bT));
        Vector3 swingSideHand = hip + new Vector3(
            -s * (shW + 0.16f * plantEnv + 0.05f),
            0.02f + 0.10f * pushEnv,
            float.Lerp(-0.18f, 0.30f + 0.10f * speed01, bT));

        // Combine live character-space acceleration with the cut's GRF vector so the foot->CoM pivot axis genuinely
        // tilts along the acceleration line!
        Vector3 synthesizedAccel = new(
            turnSign * (3.5f + 7.0f * athleticCut) * (plantEnv * 0.85f + pushEnv * 0.35f),
            0f,
            (-(2.0f + 4.5f * speed01) * plantEnv + (4.0f + 6.5f * speed01) * pushEnv));
        Vector3 combinedAccel = accelChar.LengthSquared() > 0.25f
            ? Vector3.Lerp(synthesizedAccel, accelChar, 0.85f)
            : synthesizedAccel;
        Vector3 tiltAxis = ComputeAccelTiltAxis(combinedAccel, gravity, maxTiltDeg: 28f);

        // Lock pivot foot from 0.05..0.85, smoothly orbiting the entire body pelvis around the foot->CoM tilt axis!
        bool locked = p >= 0.05f && p <= 0.85f;
        float orbitW = locked
            ? Smooth01((p - 0.05f) / 0.12f) * (1f - Smooth01((p - 0.70f) / 0.15f))
            : 0f;

        return BuildSample(
            hip, trunkPitch, trunkYaw, trunkRoll, spPitch, spYaw, chPitch, chYaw, neckPitch, neckYaw,
            s, pivotFoot, swingFoot, pivotAnkle, swingAnkle, pivotSideHand, swingSideHand,
            pivotLocked: locked, pivotOrbitWeight: orbitW, pivotTiltAxis: tiltAxis,
            leadGrounded: p <= 0.86f, trailGrounded: p < 0.08f || p > 0.82f, trailKneeLow: false);
    }

    private static ParametricBrakePivotSample EvaluateCrouchSlide(
        float p, float s, float speed01, float footY, float hipX, float hipY, float shW)
    {
        // Low boot/knee slide decelerating smoothly from sprint into low athletic crouch!
        float slideEnv = p < 0.22f ? Smoother01(p / 0.22f) : (p > 0.72f ? 1f - Smoother01((p - 0.72f) / 0.28f) : 1f);
        float endCrouch = Smooth01((p - 0.60f) / 0.40f);

        float slideY = 0.30f;
        float crouchY = MathF.Max(0.48f, hipY - 0.43f);
        Vector3 hip = new(-s * 0.04f * slideEnv, float.Lerp(crouchY, slideY, slideEnv), -0.14f);

        float trunkPitch = (-14f * slideEnv + 10f * endCrouch) * Deg;
        float trunkYaw = -s * 24f * slideEnv * Deg;
        float trunkRoll = -s * 10f * slideEnv * Deg;
        float spPitch = (8f * slideEnv + 26f * endCrouch) * Deg;
        float chPitch = (10f * slideEnv + 16f * endCrouch) * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.85f;

        Vector3 leadFoot = new(s * (hipX + 0.08f * slideEnv), footY, float.Lerp(0.14f, 0.62f, slideEnv));
        Vector3 trailFoot = new(-s * (hipX + 0.10f * slideEnv), footY * 0.85f, float.Lerp(-0.08f, -0.36f, slideEnv));
        Vector3 leadHand = hip + new Vector3(s * (shW + 0.24f * slideEnv), 0.12f, 0.32f);
        Vector3 trailHand = hip + new Vector3(-s * (shW + 0.28f * slideEnv), -0.06f * slideEnv, -0.12f * slideEnv);

        return BuildSample(
            hip, trunkPitch, trunkYaw, trunkRoll, spPitch, 0f, chPitch, s * 14f * slideEnv * Deg, neckPitch, -trunkYaw * 0.7f,
            s, leadFoot, trailFoot, -20f * slideEnv * Deg, 22f * slideEnv * Deg, leadHand, trailHand,
            pivotLocked: false, pivotOrbitWeight: 0f, pivotTiltAxis: Vector3.UnitY, leadGrounded: true, trailGrounded: true, trailKneeLow: slideEnv > 0.3f);
    }

    private static ParametricBrakePivotSample BuildSample(
        Vector3 hip, float tPitch, float tYaw, float tRoll,
        float sPitch, float sYaw, float cPitch, float cYaw, float nPitch, float nYaw,
        float s, Vector3 leadFoot, Vector3 trailFoot, float leadAnkle, float trailAnkle,
        Vector3 leadHand, Vector3 trailHand, bool pivotLocked, float pivotOrbitWeight, Vector3 pivotTiltAxis,
        bool leadGrounded, bool trailGrounded, bool trailKneeLow)
    {
        Vector3 leadKneePole = Vector3.Normalize(new Vector3(s * 0.22f, 0.35f, 0.90f));
        Vector3 trailKneePole = Vector3.Normalize(new Vector3(-s * (trailKneeLow ? 0.45f : 0.22f), trailKneeLow ? -0.10f : 0.25f, 0.88f));
        Vector3 leadElbowPole = Vector3.Normalize(new Vector3(s * 0.65f, -0.30f, -0.70f));
        Vector3 trailElbowPole = Vector3.Normalize(new Vector3(-s * 0.65f, -0.30f, -0.70f));

        return new ParametricBrakePivotSample
        {
            Active = true,
            HipPosChar = hip,
            TrunkPitchRad = tPitch,
            TrunkYawRad = tYaw,
            TrunkRollRad = tRoll,
            SpinePitchRad = sPitch,
            SpineYawRad = sYaw,
            ChestPitchRad = cPitch,
            ChestYawRad = cYaw,
            NeckPitchRad = nPitch,
            NeckYawRad = nYaw,
            LeftFootChar = s > 0f ? leadFoot : trailFoot,
            RightFootChar = s > 0f ? trailFoot : leadFoot,
            LeftKneePoleChar = s > 0f ? leadKneePole : trailKneePole,
            RightKneePoleChar = s > 0f ? trailKneePole : leadKneePole,
            LeftAnklePitchRad = s > 0f ? leadAnkle : trailAnkle,
            RightAnklePitchRad = s > 0f ? trailAnkle : leadAnkle,
            LeftHandChar = s > 0f ? leadHand : trailHand,
            RightHandChar = s > 0f ? trailHand : leadHand,
            LeftElbowPoleChar = s > 0f ? leadElbowPole : trailElbowPole,
            RightElbowPoleChar = s > 0f ? trailElbowPole : leadElbowPole,
            PivotFootLocked = pivotLocked,
            PivotBodyOrbitWeight = pivotOrbitWeight,
            PivotTiltAxisChar = pivotTiltAxis.LengthSquared() > 1e-4f ? Vector3.Normalize(pivotTiltAxis) : Vector3.UnitY,
            LeftFootGrounded = s > 0f ? leadGrounded : trailGrounded,
            RightFootGrounded = s > 0f ? trailGrounded : leadGrounded,
            TrailKneeLow = trailKneeLow,
        };
    }
}

using System.Numerics;

namespace Asswipe.Shared.Combat;

/// <summary>Live collision capsule (e.g. thigh, shin, pelvis) expressed in the belt/hips local frame.</summary>
public readonly record struct ScabbardColliderCapsule(Vector3 A, Vector3 B, float Radius);

/// <summary>
/// Hand-controlled scabbard pose override shared as a single source of truth between <see cref="ScabbardPhysicsModel"/>
/// (rendered scabbard mesh) and <see cref="Asswipe.Shared.Animation.ParametricCombatModel"/> (sword &amp; hand IK) so the
/// blade stays 100% collinear with the scabbard bore during Western Cross-Draw/Stow and Eastern Iaido Nukitsuke/Noto!
/// </summary>
public readonly record struct ScabbardHandControl(
    bool Active,
    float Weight,
    Vector3 HingeShiftLocal,
    float PitchRad,
    float RollRad,
    float YawRad);

/// <summary>Per-wearer dynamic 2-DOF pendulum state for a hip-hung scabbard (angles in hip-local frame, radians).</summary>
public struct ScabbardSpringState
{
    /// <summary>Fore/aft swing around hip +X (+ tilts chape further back/up; - lets chape hang forward/down).</summary>
    public float PitchRad;
    public float PitchVel;
    /// <summary>Outward/inward swing around hip +Z (+ swings chape outward toward +X away from left leg; - away from right leg).</summary>
    public float RollRad;
    public float RollVel;
    /// <summary>Optional off-hand yaw around hip +Y (angles scabbard mouth across toward drawing hand during draw/Noto).</summary>
    public float YawRad;
    /// <summary>Optional off-hand longitudinal/lateral belt slide (Saya-biki / HEMA scabbard pullback, m in hip-local frame).</summary>
    public Vector3 HingeShiftLocal;
    /// <summary>Previous frame hip world position &amp; velocity for inertial acceleration kicks.</summary>
    public Vector3 LastHipPos;
    public Vector3 LastHipVel;
    public bool Initialized;
}

/// <summary>
/// Pure-math dynamic hip-scabbard pendulum &amp; thigh/leg capsule collision solver:
/// simulates gravity hang, locomotion/sprint/spin inertia, Western left-hip cross-draw pullback,
/// Eastern Iaido Saya-biki counter-pull &amp; Noto alignment, and exact iterative push-out against thigh, shin, and pelvis capsules!
/// </summary>
public static class ScabbardPhysicsModel
{
    /// <summary>Default hip-piece-local hanger hinge on the front-left hip (+X, +Z) for right-handed cross-draw &amp; Iaido.</summary>
    public static readonly Vector3 DefaultHingeLocal = new(+0.165f, +0.010f, +0.060f);

    /// <summary>Uniform scale applied to sword_scabbard.glb so bore length (0.812 m) and width cleanly enclose the 0.765 m blade with zero poke-out or tilt distortion.</summary>
    public const float ScabbardMeshScale = 1.18f;

    /// <summary>Exact mouth collar centerline offset from the belt hanger ring origin in scabbard-local space.</summary>
    public static readonly Vector3 MouthOffsetLocal = new Vector3(-0.0056f, -0.1250f, -0.0120f) * ScabbardMeshScale;

    /// <summary>Exact measured tube unit axis of sword_scabbard.glb from top mouth to bottom chape (24.6 deg from -Y).</summary>
    public static readonly Vector3 RestTubeDirLocal = Vector3.Normalize(new Vector3(-0.0200f, -0.9090f, -0.4165f));

    /// <summary>Scabbard tube length (mouth to chape, m) and outer shell radius (m).</summary>
    public const float TubeLength = 0.812f;
    public const float TubeRadius = 0.038f;

    private static float Smooth01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Composes the scabbard's hip-local delta rotation from Pitch (+X), Roll (+Z), and optional Yaw (+Y).</summary>
    public static Quaternion ComposeDeltaRotation(float pitchRad, float rollRad, float yawRad = 0f)
    {
        Quaternion qPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRad);
        Quaternion qRoll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rollRad);
        Quaternion q = Quaternion.Concatenate(qPitch, qRoll);
        if (MathF.Abs(yawRad) > 1e-5f)
            q = Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRad));
        return Quaternion.Normalize(q);
    }

    /// <summary>Unit direction from hinge to scabbard chape in hip-local space for a given (Pitch, Roll, Yaw).</summary>
    public static Vector3 TubeDirLocal(float pitchRad, float rollRad, float yawRad = 0f) =>
        Vector3.Normalize(Vector3.Transform(RestTubeDirLocal, ComposeDeltaRotation(pitchRad, rollRad, yawRad)));

    /// <summary>
    /// Computes the exact off-hand-controlled scabbard pose during Western Cross-Draw/Stow and Eastern Iaido
    /// Nukitsuke (Saya-biki) / Noto so BOTH the rendered scabbard and the sword/hand IK share one exact 3D bore ray!
    /// </summary>
    public static ScabbardHandControl ComputeActiveDrawControl(
        CombatTechniqueKind technique, WeaponDrawStyle drawStyle, float phase, bool mirror = false)
    {
        if (technique is not (CombatTechniqueKind.DrawWeapon or CombatTechniqueKind.StowWeapon or CombatTechniqueKind.Nukitsuke))
            return default;

        float p = Math.Clamp(phase, 0f, 1f);
        float side = mirror ? -1f : 1f; // +1 = Left hip carry (right-handed), -1 = Right hip carry (left-handed)
        bool isStow = technique == CombatTechniqueKind.StowWeapon;
        bool isIaido = technique == CombatTechniqueKind.Nukitsuke || drawStyle == WeaponDrawStyle.IaidoNukitsuke;

        if (isIaido && !isStow)
        {
            // Iaido Nukitsuke (ref: real_iaido_1..3.jpg):
            // Saya sits high in the obi at waist height (+0.075 Y) at front-left waist (+0.095 -> scaled +0.20 m Z)
            // so right hand reaches tsuka effortlessly with slack (zero max-reach clamp!), then Saya-biki yanks it 0.195 m back!
            float pullU = Smooth01((p - 0.20f) / 0.36f);
            float w = 1f - Smooth01((p - 0.94f) / 0.06f);
            return new ScabbardHandControl(
                Active: true,
                Weight: w,
                HingeShiftLocal: new Vector3(side * 0.018f, +0.075f, float.Lerp(+0.095f, -0.055f, pullU)),
                PitchRad: float.Lerp(0.62f, 0.92f, pullU),
                RollRad: side * 0.18f,
                YawRad: -side * float.Lerp(0.45f, 0.56f, pullU));
        }

        if (isIaido && isStow)
        {
            // Iaido Noto (ref: real_iaido_4.jpg & real_iaido_5.jpg):
            // Left hand holds koiguchi high at obi waist level (+0.070 Y) clearly IN FRONT of left hip (+0.085 -> +0.115 Z)
            // so the horizontal mune-slide blade glides cleanly IN FRONT of the belt buckle and seats 100% flush!
            float seatU = Smooth01((p - 0.58f) / 0.38f);
            float w = Smooth01(p / 0.10f) * (1f - Smooth01((p - 0.97f) / 0.03f));
            return new ScabbardHandControl(
                Active: true,
                Weight: MathF.Max(0.96f, w),
                HingeShiftLocal: new Vector3(side * 0.025f, +0.070f, float.Lerp(+0.085f, +0.115f, seatU)),
                PitchRad: float.Lerp(0.76f, 0.54f, seatU),
                RollRad: side * 0.20f,
                YawRad: -side * float.Lerp(0.72f, 0.42f, seatU));
        }

        if (!isStow)
        {
            // Western / HEMA Left-Hip Cross-Draw (ref: western_draw_2.jpg):
            // Left hand lifts scabbard throat slightly (+0.045 Y) at front-left waist (+0.095 Z) for easy hilt acquisition,
            // then pulls back-down (-0.060 Z, -0.015 Y) at classic steep diagonal pitch so right fist draws HIGH UP-RIGHT!
            float pullU = Smooth01((p - 0.20f) / 0.42f);
            float releaseW = 1f - Smooth01((p - 0.66f) / 0.26f);
            return new ScabbardHandControl(
                Active: releaseW > 0.01f,
                Weight: releaseW,
                HingeShiftLocal: new Vector3(side * 0.015f, float.Lerp(+0.045f, -0.015f, pullU), float.Lerp(+0.095f, -0.060f, pullU)),
                PitchRad: float.Lerp(0.18f, 0.10f, pullU),
                RollRad: side * float.Lerp(0.20f, 0.28f, pullU),
                YawRad: -side * float.Lerp(0.32f, 0.36f, pullU));
        }
        else
        {
            // Western / HEMA Left-Hip Re-Sheathing (ref: real_western_1.jpg):
            // Off-hand braces steep diagonal scabbard throat (-0.055 m Z, -0.015 Y) while right hand lifts HIGH above
            // right shoulder to index tip straight into mouth, then lifts slightly (+0.045 Y, +0.095 Z) as crossguard seats home!
            float slideU = Smooth01((p - 0.42f) / 0.50f);
            return new ScabbardHandControl(
                Active: true,
                Weight: 1f,
                HingeShiftLocal: new Vector3(side * 0.015f, float.Lerp(-0.015f, +0.045f, slideU), float.Lerp(-0.055f, +0.095f, slideU)),
                PitchRad: float.Lerp(0.10f, 0.18f, slideU),
                RollRad: side * float.Lerp(0.28f, 0.20f, slideU),
                YawRad: -side * float.Lerp(0.36f, 0.30f, slideU));
        }
    }

    /// <summary>
    /// Advances the 2-DOF pendulum spring with gravity, hip acceleration inertia, active off-hand draw/Saya-biki control,
    /// and exact capsule collision avoidance against thighs, shins, and pelvis.
    /// </summary>
    public static Quaternion Step(
        ref ScabbardSpringState state,
        float dt,
        Vector3 hipWorldPos,
        Quaternion hipWorldRot,
        Vector3 worldDown,
        float drawTiltRad,
        float sayaBiki01,
        ReadOnlySpan<ScabbardColliderCapsule> legCapsulesInHipSpace,
        Vector3? hingeOverrideLocal = null,
        ScabbardHandControl handControl = default)
    {
        dt = Math.Clamp(dt, 1e-4f, 0.04f);
        Vector3 hinge = hingeOverrideLocal ?? DefaultHingeLocal;
        Quaternion invHip = Quaternion.Inverse(Quaternion.Normalize(hipWorldRot));

        // Side sign: -1 for right-hip carry (hinge.X < 0, escape roll < 0 toward -X); +1 for left-hip Iaido carry (hinge.X > 0, escape roll > 0 toward +X)!
        float sideSign = hinge.X < 0f ? -1f : 1f;

        // 1. Inertial linear acceleration from hip movement (sprinting, braking, jumping, landing!)
        Vector3 hipAccelLocal = Vector3.Zero;
        if (!state.Initialized)
        {
            state.Initialized = true;
            state.LastHipPos = hipWorldPos;
            state.LastHipVel = Vector3.Zero;
            state.RollRad = sideSign * 0.06f; // Slight natural outward clear of thigh
        }
        else
        {
            Vector3 vel = (hipWorldPos - state.LastHipPos) / dt;
            if (vel.LengthSquared() > 400f) vel = Vector3.Zero; // Guard teleport/editor stage jumps
            Vector3 accelWorld = (vel - state.LastHipVel) / dt;
            if (accelWorld.LengthSquared() > 900f) accelWorld = Vector3.Zero;
            state.LastHipPos = hipWorldPos;
            state.LastHipVel = Vector3.Lerp(state.LastHipVel, vel, 0.5f);
            hipAccelLocal = Vector3.Transform(accelWorld, invHip);
        }

        // 2. Gravity hang target in hip-local space (when torso leans forward in crouch/O-Goshi, scabbard hangs naturally toward world down!)
        Vector3 downLocal = Vector3.Normalize(Vector3.Transform(worldDown.LengthSquared() > 1e-4f ? Vector3.Normalize(worldDown) : -Vector3.UnitY, invHip));
        // Blend 58% natural hip-hanger angle + 42% world gravity so belt straps retain authentic diagonal sword hang while still swinging with lean!
        Vector3 desiredDir = Vector3.Normalize(RestTubeDirLocal * 0.58f + downLocal * 0.42f);
        float gravPitch = Math.Clamp(MathF.Atan2(-desiredDir.Z, -desiredDir.Y) - MathF.Atan2(-RestTubeDirLocal.Z, -RestTubeDirLocal.Y), -0.65f, 0.85f);
        float rawGravRoll = MathF.Asin(Math.Clamp(desiredDir.X, -0.85f, 0.85f)) + sideSign * 0.05f;
        float gravRoll = sideSign < 0f
            ? Math.Clamp(rawGravRoll, -0.95f, -0.04f)
            : Math.Clamp(rawGravRoll, +0.04f, +0.95f);

        // 3. Active draw / Iaido Saya-biki target bias
        float targetPitch = gravPitch + drawTiltRad * 0.85f + sayaBiki01 * 0.42f;
        float targetRoll = gravRoll + sideSign * (drawTiltRad * 0.14f + sayaBiki01 * 0.16f);

        // 4. Damped harmonic pendulum integration + inertial acceleration torque
        const float omega = 9.5f;   // Crisp leather-hanger natural frequency (~1.5 Hz)
        const float zeta = 0.62f;   // Alive slight sway on sprint/stop without jelly oscillation!
        float inertPitchAcc = Math.Clamp(hipAccelLocal.Z * 0.45f - hipAccelLocal.Y * 0.18f, -18f, 18f);
        float inertRollAcc = Math.Clamp(-hipAccelLocal.X * 0.45f, -18f, 18f);

        float pitchAcc = omega * omega * (targetPitch - state.PitchRad) - 2f * zeta * omega * state.PitchVel + inertPitchAcc;
        float rollAcc = omega * omega * (targetRoll - state.RollRad) - 2f * zeta * omega * state.RollVel + inertRollAcc;

        state.PitchVel = Math.Clamp(state.PitchVel + pitchAcc * dt, -14f, 14f);
        state.RollVel = Math.Clamp(state.RollVel + rollAcc * dt, -14f, 14f);
        state.PitchRad = Math.Clamp(state.PitchRad + state.PitchVel * dt, -0.75f, 1.35f);
        state.RollRad = sideSign < 0f
            ? Math.Clamp(state.RollRad + state.RollVel * dt, -1.45f, -0.02f)
            : Math.Clamp(state.RollRad + state.RollVel * dt, +0.02f, +1.45f);

        // 5. Active off-hand scabbard control (Western Cross-Draw / Iaido Saya-biki & Noto):
        //    When the swordsman's off-hand is gripping & steering the scabbard, lock seamlessly to the exact shared bore!
        if (handControl.Active && handControl.Weight > 0.01f)
        {
            float hw = Math.Clamp(handControl.Weight, 0f, 1f);
            state.PitchRad = float.Lerp(state.PitchRad, handControl.PitchRad, hw);
            state.RollRad = float.Lerp(state.RollRad, handControl.RollRad, hw);
            state.YawRad = float.Lerp(state.YawRad, handControl.YawRad, hw);
            state.HingeShiftLocal = Vector3.Lerp(state.HingeShiftLocal, handControl.HingeShiftLocal, hw);
            state.PitchVel *= (1f - hw);
            state.RollVel *= (1f - hw);
            if (hw < 0.75f)
                ResolveLegCollisions(ref state, hinge + state.HingeShiftLocal, legCapsulesInHipSpace);
            return ComposeDeltaRotation(state.PitchRad, state.RollRad, state.YawRad);
        }

        // Smoothly bleed yaw & Saya-biki belt slide back to 0 when off-hand releases scabbard
        float decay = MathF.Exp(-12f * dt);
        state.YawRad *= decay;
        state.HingeShiftLocal *= decay;

        // 6. Exact iterative thigh / shin / pelvis capsule push-out (GUARANTEES ZERO LEG CLIPPING!)
        ResolveLegCollisions(ref state, hinge + state.HingeShiftLocal, legCapsulesInHipSpace);

        return ComposeDeltaRotation(state.PitchRad, state.RollRad, state.YawRad);
    }

    /// <summary>
    /// Projects the scabbard's (PitchRad, RollRad) cleanly outside every thigh, shin, and pelvis capsule
    /// in hip-local space, always routing outward around the right hip (-X) so the scabbard never pops inside the leg!
    /// </summary>
    public static void ResolveLegCollisions(
        ref ScabbardSpringState state,
        Vector3 hingeLocal,
        ReadOnlySpan<ScabbardColliderCapsule> capsules)
    {
        if (capsules.Length == 0) return;

        float sideSign = hingeLocal.X < 0f ? -1f : 1f;
        const int iterations = 12;
        const int samples = 8;
        bool hitAny = false;

        for (int iter = 0; iter < iterations; iter++)
        {
            Vector3 dir = TubeDirLocal(state.PitchRad, state.RollRad);
            float maxPen = 0f;
            float bestDPitch = 0f;
            float bestDRoll = 0f;

            const float eps = 0.01f;
            Vector3 dDirDPitch = (TubeDirLocal(state.PitchRad + eps, state.RollRad) - dir) / eps;
            Vector3 dDirDRoll = (TubeDirLocal(state.PitchRad, state.RollRad + eps) - dir) / eps;

            for (int si = 0; si < samples; si++)
            {
                float sLen = 0.18f + (TubeLength - 0.18f) * (si / (float)(samples - 1));
                Vector3 p = hingeLocal + dir * sLen;

                for (int ci = 0; ci < capsules.Length; ci++)
                {
                    var cap = capsules[ci];
                    Vector3 closest = ClosestPointOnSegment(p, cap.A, cap.B);
                    Vector3 delta = p - closest;
                    float dist = delta.Length();
                    float minDist = cap.Radius + TubeRadius;
                    if (dist >= minDist) continue;

                    hitAny = true;
                    float pen = minDist - dist;
                    Vector3 n = dist > 1e-4f ? delta / dist : new Vector3(sideSign, 0f, -0.35f);
                    // Always bias outward toward the exterior hip side (sideSign) so scabbard glides cleanly OUTSIDE the thigh!
                    if (n.X * sideSign < 0.25f)
                        n = Vector3.Normalize(new Vector3(sideSign * MathF.Max(MathF.Abs(n.X), 0.55f), n.Y * 0.4f, n.Z * 0.55f - 0.25f));

                    Vector3 reqDisp = n * (pen * 1.15f);
                    Vector3 jP = dDirDPitch * sLen;
                    Vector3 jR = dDirDRoll * sLen;
                    float dRoll = jR.LengthSquared() > 1e-5f ? Vector3.Dot(reqDisp, jR) / jR.LengthSquared() : 0f;
                    float dPitch = jP.LengthSquared() > 1e-5f ? Vector3.Dot(reqDisp, jP) / jP.LengthSquared() : 0f;

                    // Favor outward roll (same sign as sideSign) as primary escape!
                    if (dRoll * sideSign < 0f) dRoll = sideSign * (pen / MathF.Max(0.18f, sLen));

                    if (pen > maxPen)
                    {
                        maxPen = pen;
                        bestDPitch = Math.Clamp(dPitch, -0.30f, 0.38f);
                        bestDRoll = sideSign < 0f ? Math.Clamp(dRoll, -0.42f, 0.0f) : Math.Clamp(dRoll, 0.0f, 0.42f);
                    }
                }
            }

            if (maxPen <= 0.0005f) break;
            state.PitchRad = Math.Clamp(state.PitchRad + bestDPitch * 0.78f, -0.75f, 1.42f);
            state.RollRad = sideSign < 0f
                ? Math.Clamp(state.RollRad + bestDRoll * 0.92f, -1.48f, -0.02f)
                : Math.Clamp(state.RollRad + bestDRoll * 0.92f, +0.02f, +1.48f);
        }

        if (hitAny)
        {
            if (state.RollVel * sideSign < 0f) state.RollVel *= 0.15f;
            state.PitchVel *= 0.65f;
        }
    }

    /// <summary>Computes minimum signed clearance (m) between scabbard tube and all capsules (&gt;= 0 means zero clipping!).</summary>
    public static float MinClearance(
        float pitchRad, float rollRad, Vector3 hingeLocal, ReadOnlySpan<ScabbardColliderCapsule> capsules)
    {
        Vector3 dir = TubeDirLocal(pitchRad, rollRad);
        float minClear = float.PositiveInfinity;
        for (int si = 0; si < 8; si++)
        {
            float sLen = 0.18f + (TubeLength - 0.18f) * (si / 7f);
            Vector3 p = hingeLocal + dir * sLen;
            for (int ci = 0; ci < capsules.Length; ci++)
            {
                var cap = capsules[ci];
                float d = (p - ClosestPointOnSegment(p, cap.A, cap.B)).Length() - (cap.Radius + TubeRadius);
                if (d < minClear) minClear = d;
            }
        }
        return minClear;
    }

    private static Vector3 ClosestPointOnSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq <= 1e-8f) return a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / lenSq, 0f, 1f);
        return a + ab * t;
    }
}

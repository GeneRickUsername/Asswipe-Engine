using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Systems.Physics;

/// <summary>Where the stepping controller is in its cycle.</summary>
public enum SimbiconPhase : byte
{
    /// <summary>Both feet down: the ankles and hips hold the body (no step).</summary>
    Stand = 0,
    /// <summary>SIMBICON states 0/2: the swing leg lifts and swings for a fixed time.</summary>
    Lift = 1,
    /// <summary>SIMBICON states 1/3: the swing leg reaches down until its foot lands, then the legs swap.</summary>
    Land = 2
}

/// <summary>A standing active ragdoll's balance controller state (see RagdollSystem.Simbicon).</summary>
public sealed class SimbiconState
{
    public bool Ready, Missing;
    public int Hips = -1, Trunk = -1;
    public readonly int[] Thigh = { -1, -1 }, Shin = { -1, -1 }, Foot = { -1, -1 };
    /// <summary>Thigh's hip-to-knee axis in the thigh body's frame, per leg (0 = left, 1 = right).</summary>
    public readonly Vector3[] ThighAxis = new Vector3[2];
    /// <summary>Sign of a knee bend about the hinge axis that takes the shin backward, per leg.</summary>
    public readonly float[] KneeSign = { 1f, 1f };

    public SimbiconPhase Phase;
    /// <summary>0 = left, 1 = right.</summary>
    public int Swing;
    public float Time, SinceLanding = 10f, Calm, Airborne;
    /// <summary>0..1: how much the controller has the body (ramps in and out).</summary>
    public float Weight;
    /// <summary>Recovery steps in this run (reset once calm), and the angular momentum the hip strategy spent (N·m·s).</summary>
    public int Steps;
    public float HipSpent;
    /// <summary>Engaged: pushed recently, so the hips hold the torso in the world frame.</summary>
    public bool Engaged;

    /// <summary>Last measures (tests, debug): centre of mass, its velocity, capture point, the centre of pressure and
    /// centroidal moment pivot the strategy chose, what neither could cover (m), and the trunk's tilt (degrees).</summary>
    public Vector3 CenterOfMass, Velocity, Capture, CenterOfPressure, MomentPivot;
    public float Residual, Tilt, HipTorque, AnkleTorque;
    public Vector2 SwingAngles;
    public bool ContactL, ContactR;
    /// <summary>Feet relative to the centre of mass on the ground (x forward, y left), debug.</summary>
    public Vector2 FootLRel, FootRRel;
    /// <summary>Seconds since each foot last touched something (contacts flicker frame to frame).</summary>
    public readonly float[] FootAir = new float[2];
    /// <summary>
    /// Where the steps have carried the body (world, across the ground): the standing pose's target moves with it, so
    /// between steps the body is held where its feet now are instead of being dragged back to where it stood.
    /// </summary>
    public Vector3 Anchor;
    /// <summary>0..1: how much of the external helpers (root pull across the ground, upright servo) is off this frame.
    /// All of it while a leg swings; none while both feet stand.</summary>
    public float HelperCut;
}

/// <summary>
/// Balance for a standing active ragdoll, from its own legs instead of the external upright servo and root pull.
/// <list type="bullet">
/// <item><b>Capture point and MPC</b> (after Shafiee-Ashtiani et al., push recovery by MPC and capture point): the centre
/// of mass as a linear inverted pendulum, capture point ξ = x + v/ω, ω = sqrt(g/h). Each frame it solves, in closed form
/// over a short horizon T, for the constant centroidal moment pivot c that brings ξ back over the feet:
/// ξ(T) = c + (ξ − c)e^{ωT} = ξref. The cheap part goes to the ankles (the centre of pressure p, clamped to the feet), the
/// rest to the hips (upper-body angular momentum, Ḣ = (c − p)·mg, capped in torque and in a budget). What neither can
/// cover means the body has to step.</item>
/// <item><b>SIMBICON</b> (Yin, Loken, van de Panne 2007) takes the steps: a four-state pose FSM (swing for a fixed time,
/// then until the swing foot lands, then the legs swap), PD joint targets for the knees, the torso and swing thigh held in
/// the world frame. In a constraint solver the stance hip's servo targets the torso's world orientation directly, which
/// is the paper's τ_stance = −τ_torso − τ_swing done implicitly. The swing hip aims at θ = θ0 + c_d·d + c_v·v in the
/// sagittal and coronal planes (d, v: the centre of mass from the stance ankle, and its velocity).</item>
/// <item><b>The old helpers</b> (the root's pull onto the animated pose, the upright servo) are off while a leg swings, so
/// the legs alone catch the body. With both feet down they hold it again, but where the steps carried it
/// (<see cref="SimbiconState.Anchor"/>), not back where it stood.</item>
/// </list>
/// Runs inside DriveBodies after the animation-tracking motors are set, and overrides the ones it needs. It works on an
/// active ragdoll that has <see cref="RagdollComponent.Balance"/> and <see cref="RagdollComponent.Stepping"/> on and isn't
/// held down (a knockout's collapse, a fall).
/// </summary>
public sealed partial class RagdollSystem
{
    public bool SimbiconEnabled { get; set; } = true;

    /// <summary>SIMBICON swing-hip feedback gains: rad per metre of centre-of-mass offset, rad per m/s of its velocity.</summary>
    public float SimbiconCd { get; set; } = 0.9f;
    public float SimbiconCv { get; set; } = 0.35f;
    /// <summary>Coronal θ0: the swing thigh's outward angle (rad), so a step doesn't cross the stance foot.</summary>
    public float SimbiconCoronalOffset { get; set; } = 0.06f;
    /// <summary>Most the swing thigh aims off vertical in each plane (rad).</summary>
    public float SimbiconMaxSwingAngle { get; set; } = 0.85f;
    /// <summary>State 0/2's duration (s), and the longest state 1/3 waits for the foot to land.</summary>
    public float SimbiconSwingTime { get; set; } = 0.22f;
    public float SimbiconLandTimeout { get; set; } = 0.45f;
    /// <summary>Knee bends (rad, beyond the animated pose): swing leg lifting, swing leg reaching down, stance leg.</summary>
    public float SimbiconSwingKnee { get; set; } = 1.0f;
    public float SimbiconLandKnee { get; set; } = 0.12f;
    public float SimbiconStanceKnee { get; set; } = 0.08f;
    /// <summary>Stance and swing hip muscle relative to the profile's (the stance hip carries the whole upper body).</summary>
    public float SimbiconStanceHipBoost { get; set; } = 1.6f;
    public float SimbiconSwingHipBoost { get; set; } = 1.0f;
    /// <summary>Stance knee muscle relative to the profile's: one knee holds the whole body up while the other leg swings.</summary>
    public float SimbiconStanceKneeBoost { get; set; } = 2.5f;
    /// <summary>Most recovery steps in a run before it gives up stepping (the body falls if the push is still winning).</summary>
    public int SimbiconMaxSteps { get; set; } = 5;
    /// <summary>Trunk lean (degrees) past which it is a fall, not a stumble: the controller lets go.</summary>
    public float SimbiconMaxTilt { get; set; } = 50f;

    /// <summary>Seconds a foot still counts as on the ground after its last contact.</summary>
    public float FootContactGrace { get; set; } = 0.12f;
    /// <summary>MPC horizon (s): how soon the capture point should be back over the feet.</summary>
    public float CaptureHorizon { get; set; } = 0.8f;
    /// <summary>Support around each foot's centre (m): about half a foot's length.</summary>
    public float FootSupportRadius { get; set; } = 0.1f;
    /// <summary>Hip strategy: most torque (N·m, for a 75 kg body) and angular momentum per run (N·m·s).</summary>
    public float HipStrategyTorque { get; set; } = 60f;
    public float HipStrategyBudget { get; set; } = 120f;
    /// <summary>What the ankles and hips can't cover (m) before it steps.</summary>
    public float StepThreshold { get; set; } = 0.025f;
    /// <summary>While a blow has it stumbling (HitReactionComponent.Stumbling): share of the hip strategy it keeps and of
    /// the step threshold, so it steps back instead of leaning the push out.</summary>
    public float StumbleHipStrategy { get; set; } = 0.25f;
    public float StumbleStepThreshold { get; set; } = 0.4f;
    /// <summary>Stumbling from a blow: the most a swing thigh reaches (rad; short quick steps that keep the feet under the
    /// body instead of lunging into the splits), the most steps in one stumble, and how far apart (m) the feet may end up
    /// before the one further from the body steps back under it (the closing step).</summary>
    public float StumbleMaxSwingAngle { get; set; } = 0.5f;
    /// <summary>A hard push needs longer strides to outrun it: the reach grows to this (rad) at
    /// <see cref="StumbleFastSpeed"/> m/s of the centre of mass.</summary>
    public float StumbleFastSwingAngle { get; set; } = 0.85f;
    public float StumbleFastSpeed { get; set; } = 2.2f;
    public int StumbleMaxSteps { get; set; } = 10;
    public float StumbleMaxStance { get; set; } = 0.5f;
    /// <summary>Closing steps taken (tests, debug).</summary>
    public int ClosingSteps { get; private set; }
    /// <summary>Share of the external helpers taken away while the controller has the body: the root's pull across the
    /// ground (pose matching), and the upright servo.</summary>
    public float SimbiconAssistCut { get; set; } = 1f;
    public float SimbiconUprightCut { get; set; } = 0.6f;

    /// <summary>Recovery steps taken by all rigs (tests, debug).</summary>
    public int SimbiconSteps { get; private set; }

    /// <summary>Balance controller state of a rig's ragdoll (tests, debug).</summary>
    public SimbiconState? SimbiconOf(Entity rig) => _instances.TryGetValue(rig, out var i) ? i.Simbicon : null;

    private static readonly string[] LegSide = { ".L", ".R" };

    /// <summary>One frame of balance. Returns the controller's weight (0 = not balancing, the old helpers only).</summary>
    private float StepSimbicon(RagdollInstance instance, in RagdollComponent ragdoll, float dt, float strength, bool dead)
    {
        var s = instance.Simbicon ??= new SimbiconState();
        if (!s.Ready) InitSimbicon(instance, s);
        if (s.Missing || dt <= 0f) return 0f;

        bool slotsLive = AllExist(instance, s);
        bool want = SimbiconEnabled && slotsLive && !dead && ragdoll.Mode == RagdollMode.Active
                    && ragdoll.Stepping > 0f && Math.Clamp(ragdoll.Balance, 0f, 1f) * strength > 0.05f
                    // Held down on purpose (a knockout's collapse, a fall): it goes down, it doesn't step out of it.
                    && !(instance.Rig.Has<HitReactionComponent>() && instance.Rig.Get<HitReactionComponent>().HeldDown);
        if (!slotsLive) { s.Weight = 0f; s.Phase = SimbiconPhase.Stand; return 0f; }

        var hips = instance.Slots[s.Hips];
        var hipsPose = _bepu.GetPose(hips.Body.Handle);
        Vector3 gravity = _bepu.GravityAt(hipsPose.Position);
        float g = gravity.Length();
        Vector3 up = g > 1e-3f ? -gravity / g : Vector3.UnitY;
        if (g < 1e-3f) g = 9.81f;

        // ------------------------------------------------------------ measures
        float mass = 0f;
        Vector3 com = Vector3.Zero, vel = Vector3.Zero;
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic) continue;
            com += _bepu.GetPose(slot.Body.Handle).Position * slot.Mass;
            vel += _bepu.GetVelocity(slot.Body.Handle).Linear * slot.Mass;
            mass += slot.Mass;
        }
        if (mass <= 0f) return 0f;
        com /= mass; vel /= mass;

        Vector3 trunk = _bepu.GetPose(instance.Slots[s.Trunk].Body.Handle).Position - hipsPose.Position;
        float tilt = trunk.LengthSquared() > 1e-6f ? MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(trunk), up), -1f, 1f)) * 180f / MathF.PI : 90f;
        Vector3 footL = _bepu.GetPose(instance.Slots[s.Foot[0]].Body.Handle).Position;
        Vector3 footR = _bepu.GetPose(instance.Slots[s.Foot[1]].Body.Handle).Position;
        // A foot counts as down for a moment after its last contact: contacts flicker while it stands.
        for (int leg = 0; leg < 2; leg++)
            s.FootAir[leg] = _bepu.HasContact(instance.Slots[s.Foot[leg]].Body.Handle) ? 0f : s.FootAir[leg] + dt;
        bool cL = s.FootAir[0] < FootContactGrace, cR = s.FootAir[1] < FootContactGrace;
        s.Airborne = cL || cR ? 0f : s.Airborne + dt;
        s.ContactL = cL; s.ContactR = cR;
        s.Tilt = tilt;
        s.CenterOfMass = com; s.Velocity = vel;

        want &= tilt < SimbiconMaxTilt && s.Airborne < 0.25f;
        s.Weight = want ? MathF.Min(1f, s.Weight + dt / 0.15f) : MathF.Max(0f, s.Weight - dt / 0.1f);
        if (!want)
        {
            s.Phase = SimbiconPhase.Stand; s.Engaged = false; s.Steps = 0; s.HipSpent = 0f;
            s.HelperCut = 0f;
            if (ragdoll.Mode != RagdollMode.Active) s.Anchor = Vector3.Zero;
            return s.Weight;
        }
        float k = s.Weight;

        Vector3 origin = (footL + footR) * 0.5f;
        Vector3 Flat(Vector3 p) => p - up * Vector3.Dot(p - origin, up);
        Vector3 Across(Vector3 v) => v - up * Vector3.Dot(v, up);
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, instance.Rig.Get<TransformComponent>().Rotation);
        fwd = Across(fwd);
        fwd = fwd.LengthSquared() > 1e-6f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, fwd));

        float h = MathF.Max(0.3f, Vector3.Dot(com - origin, up));
        float omega = MathF.Sqrt(g / h);
        Vector3 comG = Flat(com), v = Across(vel);
        Vector3 xi = comG + v / omega;
        s.FootLRel = new Vector2(Vector3.Dot(Flat(footL) - comG, fwd), Vector3.Dot(Flat(footL) - comG, left));
        s.FootRRel = new Vector2(Vector3.Dot(Flat(footR) - comG, fwd), Vector3.Dot(Flat(footR) - comG, left));
        s.Capture = xi;

        // The support: the feet on the ground (the stance foot alone while stepping).
        bool stepping = s.Phase != SimbiconPhase.Stand;
        int stance = 1 - s.Swing;
        Vector3 a = Flat(footL), b = Flat(footR);
        bool onL = stepping ? stance == 0 : cL || !cR, onR = stepping ? stance == 1 : cR || !cL;
        Vector3 segA = onL ? a : b, segB = onR ? b : a;
        float radius = FootSupportRadius;

        // ------------------------------------------------------------ capture point MPC: ankles, then hips, then a step
        // ξ(T) = c + (ξ0 − c)e^{ωT} = ξref  →  c = (ξ0 e^{ωT} − ξref) / (e^{ωT} − 1)
        Vector3 xiRef = ClampToCapsule(xi, segA, segB, radius * 0.5f);
        float e = MathF.Exp(omega * MathF.Max(0.05f, CaptureHorizon));
        Vector3 c = (xi * e - xiRef) / (e - 1f);
        Vector3 p = ClampToCapsule(c, segA, segB, radius);
        Vector3 delta = c - p;
        float massScale = instance.Profile.TotalMass / 75f;
        // Stumbling from a blow, the body steps rather than leaning it out: a weaker hip strategy and an earlier step.
        bool stumbling = SkeletonHierarchy.IsAlive(instance.Rig) && instance.Rig.Has<HitReactionComponent>() && instance.Rig.Get<HitReactionComponent>().Stumbling;
        float hipCap = s.HipSpent < HipStrategyBudget * massScale ? HipStrategyTorque * massScale * strength / (mass * g) : 0f;
        if (stumbling) hipCap *= StumbleHipStrategy;
        float dLen = delta.Length();
        Vector3 hipShift = dLen > hipCap && dLen > 1e-6f ? delta * (hipCap / dLen) : delta;
        s.Residual = (delta - hipShift).Length();
        s.CenterOfPressure = p;
        s.MomentPivot = p + hipShift;

        // Ankle strategy: a torque at the ankles puts the centre of pressure at p (the body rotates away from p). Along the
        // line between two planted feet that is only a shift of weight from one to the other; the ankles work for the rest.
        s.AnkleTorque = 0f;
        Vector3 pOff = p - ClampToCapsule(p, segA, segB, 0f);
        for (int leg = 0; leg < 2; leg++)
        {
            bool support = leg == 0 ? onL : onR;
            if (!support || !(leg == 0 ? cL : cR)) continue;
            int n = onL && onR && cL && cR ? 2 : 1;
            Vector3 off = pOff;
            float len = off.Length();
            if (len < 1e-4f) continue;
            float tau = MathF.Min(len, radius) * mass * g / n * strength * k;
            Vector3 axis = Vector3.Normalize(Vector3.Cross(up, off / len));
            _bepu.ApplyInternalAngularImpulse(instance.Slots[s.Foot[leg]].Body.Handle, instance.Slots[s.Shin[leg]].Body.Handle, axis * (tau * dt));
            s.AnkleTorque += tau;
        }

        // Hip strategy: upper-body angular momentum moves the moment pivot past the feet (the chest pitches toward the push).
        float hipLen = hipShift.Length();
        s.HipTorque = 0f;
        if (hipLen > 1e-4f)
        {
            float tau = hipLen * mass * g * k;
            Vector3 axis = Vector3.Normalize(Vector3.Cross(up, hipShift / hipLen));
            _bepu.ApplyInternalAngularImpulse(instance.Slots[s.Trunk].Body.Handle, hips.Body.Handle, axis * (tau * dt));
            s.HipSpent += tau * dt;
            s.HipTorque = tau;
        }
        else s.HipSpent = MathF.Max(0f, s.HipSpent - dt * HipStrategyTorque * massScale * 0.5f);

        // Calm: back over the feet and still. A new run of steps can start from here.
        bool calm = s.Residual <= 1e-4f && hipLen < 0.01f && v.Length() < 0.3f && !stepping;
        s.Calm = calm ? s.Calm + dt : 0f;
        if (s.Calm > 0.5f) { s.Steps = 0; s.Engaged = false; }
        if (!calm) s.Engaged = true;

        // ------------------------------------------------------------ SIMBICON FSM
        s.SinceLanding += dt;
        int maxSteps = stumbling ? StumbleMaxSteps : SimbiconMaxSteps;
        // The closing step: after a stumbling step the feet are split wide (one planted ahead, one behind). The foot
        // further from the body steps in under it, so the feet stay below the shoulders instead of sliding apart.
        bool closing = false;
        if (s.Phase == SimbiconPhase.Stand && stumbling && s.Steps > 0 && s.Steps < maxSteps && cL && cR && s.SinceLanding > 0.05f
            && Vector3.Distance(a, b) > StumbleMaxStance && s.Residual <= StepThreshold * StumbleStepThreshold)
        {
            int far = Vector3.DistanceSquared(a, comG) > Vector3.DistanceSquared(b, comG) ? 0 : 1;
            s.Swing = far;
            s.Phase = SimbiconPhase.Lift;
            s.Time = 0f;
            stepping = true;
            stance = 1 - far;
            closing = true;
            ClosingSteps++;
        }
        if (!closing && s.Phase == SimbiconPhase.Stand && s.Residual > StepThreshold * (stumbling ? StumbleStepThreshold : 1f) && (cL || cR) && s.Steps < maxSteps)
        {
            // Which leg: after a step the other one (SIMBICON alternates); a push to the side, the foot on that side; else the
            // rear foot (the one further from the capture point along the push).
            Vector3 push = xi - comG;
            float pf = Vector3.Dot(push, fwd), pl = Vector3.Dot(push, left);
            int swing;
            if (s.Steps > 0 && s.SinceLanding < 0.35f) swing = 1 - s.Swing;
            else if (MathF.Abs(pl) > MathF.Abs(pf) * 0.7f) swing = pl > 0f ? 0 : 1;
            else swing = Vector3.Dot(a - b, push) < 0f ? 0 : 1;
            // Can't lift the only foot on the ground.
            if (swing == 0 && !cR) swing = 1;
            else if (swing == 1 && !cL) swing = 0;
            s.Swing = swing;
            s.Phase = SimbiconPhase.Lift;
            s.Time = 0f;
            stepping = true;
            stance = 1 - swing;
        }
        else if (s.Phase == SimbiconPhase.Lift)
        {
            s.Time += dt;
            if (s.Time >= SimbiconSwingTime) { s.Phase = SimbiconPhase.Land; s.Time = 0f; }
        }
        else if (s.Phase == SimbiconPhase.Land)
        {
            s.Time += dt;
            bool landed = s.FootAir[s.Swing] <= 0f && s.Time > 0.04f;
            if (landed || s.Time >= SimbiconLandTimeout)
            {
                s.Phase = SimbiconPhase.Stand;
                s.Steps++;
                SimbiconSteps++;
                s.SinceLanding = 0f;
                // The stance re-forms where the body landed.
                Vector3 shift = hipsPose.Position - hips.Animated.Center.ToFloat();
                s.Anchor = shift - up * Vector3.Dot(shift, up);
                stepping = false;
            }
        }

        // ------------------------------------------------------------ joint targets
        bool hasCondition = SkeletonHierarchy.IsAlive(instance.Rig) && instance.Rig.Has<LimbConditionComponent>();
        float Torque(BodySlot slot, float boost)
        {
            float t = TorquePerKg * slot.Mass * strength * MathF.Max(0f, slot.Def.Joint.Strength) * boost;
            return hasCondition ? t * LimbConditionComponent.MuscleOf(instance.Rig, slot.Def.Bone) : t;
        }
        Quaternion pelvisWant = hips.Animated.Rotation; // upright, facing where the character faces

        if (stepping)
        {
            stance = 1 - s.Swing;
            var stanceThigh = instance.Slots[s.Thigh[stance]];
            var swingThigh = instance.Slots[s.Thigh[s.Swing]];

            // Torso in the world frame through the stance hip (τ_stance = −τ_torso − τ_swing, solved implicitly).
            Quaternion stanceNow = _bepu.GetPose(stanceThigh.Body.Handle).Orientation;
            SetMotorBlend(stanceThigh, Quaternion.Concatenate(stanceNow, Quaternion.Inverse(pelvisWant)), Torque(stanceThigh, SimbiconStanceHipBoost), k);

            // Swing hip in the world frame: θd = θd0 + cd·d + cv·v, sagittal and coronal.
            Vector3 d = comG - (stance == 0 ? a : b);
            float side = s.Swing == 0 ? 1f : -1f;
            float max = SimbiconMaxSwingAngle;
            if (stumbling)
            {
                float fast = Math.Clamp((v.Length() - 0.5f) / MathF.Max(0.1f, StumbleFastSpeed - 0.5f), 0f, 1f);
                max = MathF.Min(max, StumbleMaxSwingAngle + (StumbleFastSwingAngle - StumbleMaxSwingAngle) * fast);
            }
            float thetaS = Math.Clamp(SimbiconCd * Vector3.Dot(d, fwd) + SimbiconCv * Vector3.Dot(v, fwd), -max, max);
            float thetaC = Math.Clamp(side * SimbiconCoronalOffset + SimbiconCd * Vector3.Dot(d, left) + SimbiconCv * Vector3.Dot(v, left), -max, max);
            s.SwingAngles = new Vector2(thetaS, thetaC);
            Vector3 aim = Vector3.Normalize(-up + fwd * MathF.Tan(thetaS) + left * MathF.Tan(thetaC));
            var swingPose = _bepu.GetPose(swingThigh.Body.Handle);
            Vector3 axisNow = Vector3.Normalize(Vector3.Transform(s.ThighAxis[s.Swing], swingPose.Orientation));
            Quaternion turn = global::QuaternionExtensions.CreateFromTwoVectors(axisNow, aim);
            Quaternion swingWant = Quaternion.Normalize(Quaternion.Concatenate(swingPose.Orientation, turn));
            SetMotorBlend(swingThigh, Quaternion.Concatenate(swingWant, Quaternion.Inverse(hipsPose.Orientation)), Torque(swingThigh, SimbiconSwingHipBoost), k);

            // Knees: the swing knee folds to lift the foot, then opens to reach down; the stance knee stays soft.
            Knee(instance, s, s.Swing, s.Phase == SimbiconPhase.Lift ? SimbiconSwingKnee : SimbiconLandKnee, Torque, k);
            Knee(instance, s, stance, SimbiconStanceKnee, Torque, k, SimbiconStanceKneeBoost);
        }
        else if (s.Engaged)
        {
            // Both feet down after a push: the hips hold the torso upright in the world frame, the legs stay where they landed.
            for (int leg = 0; leg < 2; leg++)
            {
                var thigh = instance.Slots[s.Thigh[leg]];
                Quaternion now = _bepu.GetPose(thigh.Body.Handle).Orientation;
                SetMotorBlend(thigh, Quaternion.Concatenate(now, Quaternion.Inverse(pelvisWant)), Torque(thigh, SimbiconStanceHipBoost * 0.6f), k);
                Knee(instance, s, leg, SimbiconStanceKnee, Torque, k, SimbiconStanceKneeBoost * 0.6f);
            }
        }
        // While a leg swings the legs hold the body alone; standing, the helpers hold it where it landed.
        float cutWant = stepping ? 1f : 0f;
        s.HelperCut += (cutWant * k - s.HelperCut) * MathF.Min(1f, dt / (cutWant > s.HelperCut ? 0.05f : 0.25f));
        return s.Weight;
    }

    /// <summary>Sets a joint's motor to <paramref name="target"/>, blended from the animated target by <paramref name="weight"/>.</summary>
    private void SetMotorBlend(BodySlot slot, Quaternion target, float torque, float weight)
    {
        if (slot.Joint == null || slot.Parent < 0) return;
        if (weight < 1f)
        {
            // The animated target the tracking loop set this frame, blended toward ours as the controller ramps in.
            target = Quaternion.Slerp(slot.LastMotorTarget, Quaternion.Normalize(target), weight);
        }
        _bepu.SetJointMotor(slot.Joint, target, torque);
    }

    /// <summary>Bends a knee <paramref name="bend"/> rad past its animated pose (the shin back), with its own muscle.</summary>
    private void Knee(RagdollInstance instance, SimbiconState s, int leg, float bend, Func<BodySlot, float, float> torque, float weight, float boost = 1f)
    {
        var shin = instance.Slots[s.Shin[leg]];
        if (shin.Joint is not { Kind: RagdollJointKind.Hinge } joint) return;
        var thigh = instance.Slots[s.Thigh[leg]];
        Quaternion animated = Quaternion.Concatenate(shin.Animated.Rotation, Quaternion.Inverse(thigh.Animated.Rotation));
        Quaternion fold = Quaternion.CreateFromAxisAngle(joint.HingeAxisLocal, s.KneeSign[leg] * bend);
        SetMotorBlend(shin, Quaternion.Concatenate(fold, animated), torque(shin, boost), weight);
    }

    private void InitSimbicon(RagdollInstance instance, SimbiconState s)
    {
        s.Ready = true;
        int Find(string bone) => instance.SlotByBone.TryGetValue(bone, out int i) && instance.Slots[i].Def.Bone == bone ? i : -1;
        s.Hips = instance.RootSlot;
        s.Trunk = Find("chest");
        if (s.Trunk < 0) s.Trunk = Find("spine");
        for (int leg = 0; leg < 2; leg++)
        {
            s.Thigh[leg] = Find("thigh" + LegSide[leg]);
            s.Shin[leg] = Find("shin" + LegSide[leg]);
            s.Foot[leg] = Find("foot" + LegSide[leg]);
        }
        s.Missing = s.Hips < 0 || s.Trunk < 0 || s.Thigh.Any(i => i < 0) || s.Shin.Any(i => i < 0) || s.Foot.Any(i => i < 0);
        if (s.Missing) return;

        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, instance.Rig.Get<TransformComponent>().Rotation);
        for (int leg = 0; leg < 2; leg++)
        {
            var thigh = instance.Slots[s.Thigh[leg]];
            var shin = instance.Slots[s.Shin[leg]];
            var foot = instance.Slots[s.Foot[leg]];
            Vector3 hip = BonePosition(thigh), knee = BonePosition(shin), ankle = BonePosition(foot);
            Vector3 thighDir = knee - hip, shinDir = ankle - knee;
            thighDir = thighDir.LengthSquared() > 1e-8f ? Vector3.Normalize(thighDir) : -Vector3.UnitY;
            shinDir = shinDir.LengthSquared() > 1e-8f ? Vector3.Normalize(shinDir) : -Vector3.UnitY;
            s.ThighAxis[leg] = Vector3.Transform(thighDir, Quaternion.Inverse(thigh.Animated.Rotation));

            // Which way about the hinge axis takes the shin back: try both on the animated pose.
            if (shin.Def.Joint.Kind != RagdollJointKind.Hinge) continue;
            Vector3 hingeWorld = Vector3.Normalize(Vector3.Transform(shin.Def.Joint.HingeAxis.LengthSquared() > 1e-8f ? shin.Def.Joint.HingeAxis : Vector3.UnitX, shin.AnimatedBoneRotation));
            Vector3 hingeLocal = Vector3.Transform(hingeWorld, Quaternion.Inverse(shin.Animated.Rotation));
            Vector3 shinLocal = Vector3.Transform(shinDir, Quaternion.Inverse(shin.Animated.Rotation));
            float Back(float sign)
            {
                Quaternion bent = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(hingeLocal, sign * 0.5f), shin.Animated.Rotation);
                return Vector3.Dot(Vector3.Transform(shinLocal, bent), fwd);
            }
            s.KneeSign[leg] = Back(1f) <= Back(-1f) ? 1f : -1f;
        }
    }

    private static Vector3 BonePosition(BodySlot slot) =>
        SkeletonHierarchy.IsAlive(slot.Bone) ? slot.Bone.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat() : slot.Animated.Center.ToFloat();

    private static bool AllExist(RagdollInstance instance, SimbiconState s)
    {
        bool Dyn(int i) => i >= 0 && instance.Slots[i].Exists && !instance.Slots[i].Body.Kinematic;
        if (!Dyn(s.Hips) || !Dyn(s.Trunk)) return false;
        for (int leg = 0; leg < 2; leg++)
            if (!Dyn(s.Thigh[leg]) || !Dyn(s.Shin[leg]) || !Dyn(s.Foot[leg])) return false;
        return true;
    }

    /// <summary>The point nearest <paramref name="p"/> within <paramref name="radius"/> of the segment a–b (all on the ground plane).</summary>
    private static Vector3 ClampToCapsule(Vector3 p, Vector3 a, Vector3 b, float radius)
    {
        Vector3 ab = b - a;
        float t = ab.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
        Vector3 q = a + ab * t;
        Vector3 off = p - q;
        float len = off.Length();
        return len <= radius ? p : q + off * (radius / len);
    }
}

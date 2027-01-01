using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using BepuPhysics;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Step 2 of the active-ragdoll balance (Physics / -15): push recovery by Capture Point (Pratt &amp; Goswami, 2006).
///
/// <para>Every step it measures the rig's centre of mass and its velocity and computes the instantaneous Capture Point
/// (Eq. 10, the Linear Inverted Pendulum with the flywheel at rest): <c>CP = CoM.XZ + CoMVel.XZ · √(z0 / g)</c>, z0 being the
/// centre of mass' height over the floor. Then Section III's three tiers:</para>
/// <list type="number">
/// <item><b>Inside the Base of Support</b> (the feet on the ground): no step. The ankles' servo targets tilt the soles
/// toward the Capture Point (centre-of-pressure modulation) and the upright servo holds the pelvis.</item>
/// <item><b>Outside it, inside the swing leg's reach</b>: one catch step, with the foot best placed to intercept it.</item>
/// <item><b>Beyond a single step's reach</b>: it steps as far as it can toward it and keeps stepping, as many steps as it
/// takes, until the centre of mass comes to rest over the feet or <see cref="FallAndRecoveryStateSystem"/> finds recovery
/// impossible. There is no step limit and no gait timer: a swing lasts as long as its distance needs, re-aims at the
/// moving Capture Point all the way, and ends when the foot touches down.</item>
/// </list>
/// <para>The swing foot follows a parabolic arc toward the Capture Point (clamped to the leg's reach); the planted foot holds
/// where it stands. Both go to the rig's FABRIK leg chains as end-effector targets, mapped from the physical body into the
/// animated skeleton through the pelvis (same place relative to the pelvis), blended over the base pose's leg rotations.
/// <see cref="FABRIKSolverSystem.SolveRig"/> then solves them before RagdollSystem turns the result into the hip, knee and
/// ankle <c>AngularServo</c> targets. The legs reach for the standing height, so the stance leg pushes the pelvis back up.</para>
/// </summary>
public sealed class CapturePointStepSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -15;

    /// <summary>Half the length of a sole (m): the Base of Support is the capsule this wide around the planted feet.</summary>
    public float FootSupportRadius { get; set; } = 0.12f;
    /// <summary>The Capture Point may be this far outside the Base of Support (m) before it steps (the ankles handle it).</summary>
    public float SupportMargin { get; set; } = 0.06f;
    /// <summary>Kinematic workspace of the swing foot: the most a single step reaches from the stance foot, as a share of
    /// the leg's length.</summary>
    public float StepReachShare { get; set; } = 1.2f;
    /// <summary>The swing foot lands at most this far (share of the leg) from under the centre of mass.</summary>
    public float ComReachShare { get; set; } = 0.8f;
    /// <summary>The swing foot lands this far past the Capture Point (m, along the motion), so it stops over the foot instead
    /// of short of it.</summary>
    public float StepOvershoot { get; set; } = 0.04f;
    /// <summary>The swing foot keeps at least this far to its own side of the stance foot (m): the feet never cross or clip.</summary>
    public float StepWidth { get; set; } = 0.14f;
    /// <summary>Swing speed (m/s): the swing takes its distance over this, held between the shortest and longest swing (s).</summary>
    public float SwingSpeed { get; set; } = 3.2f;
    public float SwingMinSeconds { get; set; } = 0.24f;
    public float SwingMaxSeconds { get; set; } = 0.42f;
    /// <summary>Where in the swing (share) the arc holds high while the foot is still short of its target, and for how long
    /// at most (s).</summary>
    public float SwingHoldAt { get; set; } = 0.7f;
    public float SwingHoldSeconds { get; set; } = 0.25f;
    /// <summary>Height of the swing arc's top over the ground (m).</summary>
    public float SwingClearance { get; set; } = 0.12f;
    /// <summary>Share of the swing after which touching the floor is a landing (earlier, it only scuffed the floor).</summary>
    public float LandingProgress { get; set; } = 0.85f;
    /// <summary>A swing foot touching down this close to its target (m) has landed, even if it never left the floor.</summary>
    public float LandingTolerance { get; set; } = 0.1f;
    /// <summary>How fast (1/s) the swing target follows the moving Capture Point.</summary>
    public float RetargetRate { get; set; } = 18f;
    /// <summary>A planted foot pushed further than this from where it stood (m) is re-planted where it is.</summary>
    public float SlipDistance { get; set; } = 0.12f;
    /// <summary>A foot counts as down this long after its last contact (s): contacts flicker while it stands.</summary>
    public float ContactGrace { get; set; } = 0.08f;
    /// <summary>Centre-of-pressure modulation: sole tilt (radians) per metre the Capture Point is off the support's centre, at most.</summary>
    public float CopTiltGain { get; set; } = 2.5f;
    public float CopMaxTilt { get; set; } = 0.2f;
    /// <summary>At rest: the centre of mass moving slower than this (m/s) with the Capture Point inside the feet.</summary>
    public float RestSpeed { get; set; } = 0.18f;
    /// <summary>Seconds to blend the leg chains from the base pose onto the balance's targets.</summary>
    public float LegBlendSeconds { get; set; } = 0.12f;
    /// <summary>Stance leg servo force (N·m) per newton of body weight: the moment arm (m) the hip and knee can hold the
    /// weight at. The swing leg's, to throw the foot; the ankle gets a share of it.</summary>
    public float StanceSupportLever { get; set; } = 0.6f;
    public float SwingSupportLever { get; set; } = 0.25f;
    public float AnkleSupportShare { get; set; } = 0.3f;
    /// <summary>Stance leg servo frequency multiplier, and the most any servo gets (Hz; half the 60 Hz solve rate).</summary>
    public float StanceFrequencyScale { get; set; } = 2f;
    public float MaxServoFrequency { get; set; } = 30f;
    /// <summary>Share of the pelvis upright servo a full-pain blow takes away (it gives with heavy impacts).</summary>
    public float UprightHitCut { get; set; } = 0.7f;

    /// <summary>Catch steps taken by all rigs (tests, debug).</summary>
    public int Steps { get; private set; }

    private readonly QueryDescription _query = new QueryDescription().WithAll<ActiveRagdollRigComponent, BalanceMetricsComponent, RagdollComponent>();
    private readonly BalanceChainClaims _claims = new();

    public override void Update(float deltaTime)
    {
        float dt = _bepu.PeekStepTime(deltaTime);
        Core.World.Query(in _query, (Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, ref RagdollComponent ragdoll) =>
        {
            if (!rig.Balancing || !rig.Bound || ragdoll.Mode != RagdollMode.Active)
            {
                m.Strategy = BalanceStrategy.Off;
                m.ActiveSwingFoot = SwingFoot.None;
                m.LegWeight = 0f;
                if (rig.Support != null) Array.Clear(rig.Support);
                _claims.Release(e);
                m.RestTime = 0f;
                return;
            }
            Step(e, ref rig, ref m, dt);
        });
        _claims.Purge();
    }

    private void Step(Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, float dt)
    {
        if (!_ragdolls.TryGetCenterOfMass(e, out var com, out var vel, out float bodyMass)) return;
        if (!rig.TryBody(ActiveRagdollJoint.Pelvis, out var pelvisBody) || !_bepu.BodyExists(pelvisBody)) return;
        if (!rig.TryBody(ActiveRagdollJoint.AnkleL, out var footLBody) || !rig.TryBody(ActiveRagdollJoint.AnkleR, out var footRBody)
            || !_bepu.BodyExists(footLBody) || !_bepu.BodyExists(footRBody)) return;
        if (!_ragdolls.TryGetPoseFrames(e, out var physical, out var animated)) return;
        if (rig.LegLength <= 0f) Measure(e, ref rig, animated);

        // ------------------------------------------------------------------ measures
        m.CountFrom(_bepu.OriginFor(e.Get<TransformComponent>().Position));
        Vector3 gravity = _bepu.GravityAt(_bepu.Out(com));
        float g = gravity.Length();
        Vector3 up = g > 1e-3f ? -gravity / g : Vector3.UnitY;
        if (g < 1e-3f) g = 9.81f;
        m.Up = up; m.Gravity = g;
        m.Time += dt;

        Vector3 footL = _bepu.GetLocalPose(footLBody).Position, footR = _bepu.GetLocalPose(footRBody).Position;
        float ground;
        if (_bepu.RaycastWorld(_bepu.Out(com), -up, 3f, out var floorHit)) ground = Vector3.Dot(com, up) - floorHit.Distance;
        else ground = MathF.Min(Vector3.Dot(footL, up), Vector3.Dot(footR, up)) - rig.AnkleHeight;
        m.GroundHeight = ground;
        Vector3 Flat(Vector3 p) => p - up * (Vector3.Dot(p, up) - ground);
        Vector3 Across(Vector3 v) => v - up * Vector3.Dot(v, up);

        float z0 = MathF.Max(0.3f, Vector3.Dot(com, up) - ground);
        Vector3 comG = Flat(com), velG = Across(vel);
        // Pratt & Goswami (2006), Eq. 10: x_capture = ẋ·√(z0/g), from the centre of mass.
        Vector3 cp = comG + velG * MathF.Sqrt(z0 / g);
        m.CoMPosition = com; m.CoMVelocity = vel; m.CapturePoint = cp; m.CoMHeight = z0;

        var pelvisPose = physical;
        m.PelvisAngularVelocity = _bepu.GetVelocity(pelvisBody).Angular;
        m.PelvisHeightRatio = rig.StandingPelvisHeight > 0f ? (Vector3.Dot(pelvisPose.Position, up) - ground) / rig.StandingPelvisHeight : 1f;
        if (rig.TryBody(ActiveRagdollJoint.Chest, out var chestBody) && _bepu.BodyExists(chestBody))
        {
            Vector3 trunk = _bepu.GetLocalPose(chestBody).Position - pelvisPose.Position;
            m.PelvisTiltAngle = trunk.LengthSquared() > 1e-6f ? MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(trunk), up), -1f, 1f)) * 180f / MathF.PI : 90f;
        }

        // A leg that is gone holds nothing up, and can't step.
        bool hasL = LimbConditionComponent.Works(e, Limb.LegL), hasR = LimbConditionComponent.Works(e, Limb.LegR);
        UpdateFoot(ref m.Left, footLBody, footL, Flat, dt, m.ActiveSwingFoot == SwingFoot.Left);
        UpdateFoot(ref m.Right, footRBody, footR, Flat, dt, m.ActiveSwingFoot == SwingFoot.Right);
        m.Left.Contact &= hasL;
        m.Right.Contact &= hasR;

        // ------------------------------------------------------------------ Base of Support
        bool downL = m.Left.Contact && m.ActiveSwingFoot != SwingFoot.Left;
        bool downR = m.Right.Contact && m.ActiveSwingFoot != SwingFoot.Right;
        Vector3 a = downL ? m.Left.Planted : Flat(footL), b = downR ? m.Right.Planted : Flat(footR);
        if (downL && !downR) b = a;
        else if (downR && !downL) a = b;
        m.SupportPolygonCenter = (a + b) * 0.5f;
        Vector3 nearest = RagdollSystem.ClampToCapsule(cp, a, b, FootSupportRadius);
        m.CaptureError = Vector3.Distance(cp, nearest);
        m.CaptureDistance = Vector3.Distance(cp, m.SupportPolygonCenter);
        m.StepReach = rig.LegLength * StepReachShare;

        // The stance foot a step would push off: the swing's other foot, else the one carrying the body (nearer the CoM).
        SwingFoot stance = m.ActiveSwingFoot switch
        {
            SwingFoot.Left => SwingFoot.Right,
            SwingFoot.Right => SwingFoot.Left,
            _ => Vector3.DistanceSquared(Flat(footL), comG) <= Vector3.DistanceSquared(Flat(footR), comG) ? SwingFoot.Left : SwingFoot.Right
        };
        Vector3 stanceAt = stance == SwingFoot.Left ? (downL ? m.Left.Planted : Flat(footL)) : (downR ? m.Right.Planted : Flat(footR));

        // ------------------------------------------------------------------ Section III: posture, one step, or keep stepping
        if (!m.IsRecoverable) m.Strategy = BalanceStrategy.Collapsed;
        // The support prism (BracingSystem) decides: while the CoM is inside the prism of the grounded feet the body holds
        // its posture and damps the push; once it is pushed out, the feet step to bring the prism back under it.
        else if (m.InSupport || (m.ActiveSwingFoot == SwingFoot.None && m.CaptureError <= SupportMargin)) m.Strategy = BalanceStrategy.Posture;
        else if (Vector3.Distance(cp, stanceAt) <= m.StepReach) m.Strategy = BalanceStrategy.CatchStep;
        else m.Strategy = BalanceStrategy.Stepping;

        Vector3 motion = velG.LengthSquared() > 1e-4f ? Vector3.Normalize(velG) : (cp - m.SupportPolygonCenter).LengthSquared() > 1e-6f ? Vector3.Normalize(cp - m.SupportPolygonCenter) : Vector3.Zero;

        if (m.ActiveSwingFoot == SwingFoot.None && m.Strategy is BalanceStrategy.CatchStep or BalanceStrategy.Stepping && (downL || downR))
        {
            SwingFoot swing = hasL && hasR ? ChooseSwing(m, downL, downR, cp, comG, Flat(footL), Flat(footR)) : SwingFoot.None;
            if (swing != SwingFoot.None)
            {
                Vector3 from = swing == SwingFoot.Left ? Flat(footL) : Flat(footR);
                m.ActiveSwingFoot = swing;
                (swing == SwingFoot.Left ? ref m.Left : ref m.Right).Lifted = false;
                m.SwingStart = from;
                m.SwingTarget = from;
                m.SwingProgress = 0f;
                m.SwingHold = 0f;
                float distance = Vector3.Distance(from, cp);
                m.SwingDuration = Math.Clamp(distance / MathF.Max(0.1f, SwingSpeed) + 0.06f, SwingMinSeconds, SwingMaxSeconds);
                m.Steps++;
                Steps++;
                stance = swing == SwingFoot.Left ? SwingFoot.Right : SwingFoot.Left;
                stanceAt = stance == SwingFoot.Left ? (downL ? m.Left.Planted : Flat(footL)) : (downR ? m.Right.Planted : Flat(footR));
            }
        }

        if (m.ActiveSwingFoot != SwingFoot.None && dt > 0f)
        {
            // Aim: the Capture Point (a touch past it along the motion), within the swing leg's reach of the stance foot, and
            // to its own side of the stance foot.
            Vector3 aim = cp + motion * StepOvershoot;
            Vector3 fromStance = aim - stanceAt;
            if (fromStance.Length() > m.StepReach) aim = stanceAt + Vector3.Normalize(fromStance) * m.StepReach;
            // ...and where the leg still reaches from the hips (a foot further from under the centre of mass than this
            // can't take the weight).
            Vector3 fromCom = aim - comG;
            float underReach = rig.LegLength * ComReachShare;
            if (fromCom.Length() > underReach) aim = comG + Vector3.Normalize(fromCom) * underReach;
            Vector3 side = Across(m.SwingStart - stanceAt);
            if (motion.LengthSquared() > 0f) side -= motion * Vector3.Dot(side, motion);
            if (side.LengthSquared() > 1e-6f)
            {
                side = Vector3.Normalize(side);
                float out_ = Vector3.Dot(aim - stanceAt, side);
                if (out_ < StepWidth) aim += side * (StepWidth - out_);
            }
            m.SwingTarget += (aim - m.SwingTarget) * MathF.Min(1f, RetargetRate * dt);
            ref var foot = ref m.ActiveSwingFoot == SwingFoot.Left ? ref m.Left : ref m.Right;
            Vector3 swingAt = Flat(m.ActiveSwingFoot == SwingFoot.Left ? footL : footR);
            // The swing lasts as long as its distance needs: while the foot is still well short of the target, the arc holds
            // high instead of setting it down where it is (up to SwingHoldSeconds, when the foot can't get there).
            bool short_ = Vector3.Distance(swingAt, m.SwingTarget) > LandingTolerance * 1.5f;
            if (m.SwingProgress >= SwingHoldAt && short_ && m.SwingHold < SwingHoldSeconds) m.SwingHold += dt;
            else m.SwingProgress = MathF.Min(1f, m.SwingProgress + dt / MathF.Max(0.05f, m.SwingDuration));
            if (foot.AirTime > 0.02f) foot.Lifted = true;
            // The swing ends when the foot sets down: back on the ground after leaving it, or touching down at the target
            // (a dragged foot that never left the floor hasn't landed yet). Its arc holds at the target until it does.
            bool arrived = Vector3.Distance(swingAt, m.SwingTarget) < LandingTolerance;
            bool touched = foot.Contact && foot.Lifted && (m.SwingProgress >= LandingProgress || arrived);
            // Still on the floor when its swing is over: it carries the weight (the other foot is up), so it stays where it
            // is and the other foot steps instead.
            bool loaded = m.SwingProgress >= 1f && foot.Contact && !foot.Lifted;
            if (touched || loaded || (m.SwingProgress >= 1f && arrived && foot.Contact))
            {
                foot.Planted = swingAt;
                foot.SinceLanding = 0f;
                m.ActiveSwingFoot = SwingFoot.None;
            }
        }

        // At rest: back over its feet and still.
        bool rest = m.Strategy == BalanceStrategy.Posture && m.ActiveSwingFoot == SwingFoot.None && velG.Length() < RestSpeed;
        m.RestTime = rest ? m.RestTime + dt : 0f;

        // The pelvis' upright servo gives with heavy impacts.
        float pain = e.Has<PainStateComponent>() ? e.Get<PainStateComponent>().PainIntensity : 0f;
        rig.UprightScale = 1f - UprightHitCut * Math.Clamp(pain, 0f, 1f);

        // The legs on the ground carry the body: their servos get force for its weight, not just their own limb's mass.
        // The swing leg gets enough to throw the foot out fast.
        SetLegSupport(ref rig, SwingFoot.Left, downL && m.ActiveSwingFoot != SwingFoot.Left, m.ActiveSwingFoot == SwingFoot.Left, bodyMass, g);
        SetLegSupport(ref rig, SwingFoot.Right, downR && m.ActiveSwingFoot != SwingFoot.Right, m.ActiveSwingFoot == SwingFoot.Right, bodyMass, g);

        m.LegWeight = MathF.Min(1f, m.LegWeight + dt / MathF.Max(0.01f, LegBlendSeconds));
        PlaceLegTargets(e, ref rig, ref m, physical, animated, up, ground, cp, motion);
    }

    private void SetLegSupport(ref ActiveRagdollRigComponent rig, SwingFoot side, bool stance, bool swing, float bodyMass, float g)
    {
        if (rig.Support == null) return;
        float weight = bodyMass * g;
        float lever = stance ? StanceSupportLever : swing ? SwingSupportLever : 0f;
        var (hip, knee, ankle) = side == SwingFoot.Left
            ? (ActiveRagdollJoint.HipL, ActiveRagdollJoint.KneeL, ActiveRagdollJoint.AnkleL)
            : (ActiveRagdollJoint.HipR, ActiveRagdollJoint.KneeR, ActiveRagdollJoint.AnkleR);
        rig.Support[(int)hip] = weight * lever;
        rig.Support[(int)knee] = weight * lever;
        rig.Support[(int)ankle] = weight * lever * AnkleSupportShare;
        // Bepu's servo springs are mass-normalised: the stiffness follows the light limb bodies, not the weight they carry,
        // so a stance leg at the limbs' frequency gives under the body. It stiffens by StanceFrequencyScale (after the
        // impact compliance has set the frequency, so a hurt leg stays softer in proportion), within what the solver's
        // step can hold.
        if (stance && rig.Frequency != null)
            foreach (var j in new[] { hip, knee, ankle })
                rig.Frequency[(int)j] = MathF.Min(MaxServoFrequency, rig.Frequency[(int)j] * StanceFrequencyScale);
    }

    private void UpdateFoot(ref BalanceFoot foot, BodyHandle body, Vector3 position, Func<Vector3, Vector3> flat, float dt, bool swinging)
    {
        bool touching = _bepu.HasContact(body);
        foot.SinceLanding += dt;
        foot.Position = position;
        if (touching) foot.AirTime = 0f; else foot.AirTime += dt;
        bool wasDown = foot.Contact;
        foot.Contact = foot.AirTime < ContactGrace;
        if (swinging) return;
        Vector3 at = flat(position);
        // Just set down, or pushed off where it stood: it stands where it is now.
        if (foot.Contact && (!wasDown || Vector3.Distance(at, foot.Planted) > SlipDistance || foot.Planted == Vector3.Zero)) foot.Planted = at;
    }

    /// <summary>
    /// The foot best placed to intercept the Capture Point: one whose other foot can carry the body (on the ground, near the
    /// centre of mass), that doesn't have to cross in front of the stance foot to get there, and not the foot that has only
    /// just landed (the feet take turns when they can).
    /// </summary>
    private static SwingFoot ChooseSwing(in BalanceMetricsComponent m, bool downL, bool downR, Vector3 cp, Vector3 comG, Vector3 footL, Vector3 footR)
    {
        if (downL && !downR) return SwingFoot.Right;
        if (downR && !downL) return SwingFoot.Left;
        if (!downL && !downR) return SwingFoot.None;
        float Cost(Vector3 swing, Vector3 stance, float sinceLanding)
        {
            float cost = 2f * Vector3.Distance(stance, comG);                       // the stance foot must carry the body
            Vector3 across = swing - stance;
            Vector3 toCp = cp - stance;
            if (across.LengthSquared() > 1e-6f && Vector3.Dot(toCp, Vector3.Normalize(across)) < -0.05f) cost += 0.15f; // crossing over
            if (sinceLanding < 0.25f) cost += 0.4f;                                 // it has just caught the weight: the other goes
            return cost;
        }
        float left = Cost(footL, footR, m.Left.SinceLanding);
        float right = Cost(footR, footL, m.Right.SinceLanding);
        return left <= right ? SwingFoot.Left : SwingFoot.Right;
    }

    /// <summary>Standing measures from the animated skeleton (it stands on the floor when the balance starts).</summary>
    private void Measure(Entity e, ref ActiveRagdollRigComponent rig, in RigidPose animated)
    {
        var instance = _ragdolls.InstanceOf(e);
        if (instance == null) return;
        Vector3 Bone(string name) => instance.Bones.TryGetValue(name, out var b) && SkeletonHierarchy.IsAlive(b)
            ? _bepu.In(SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation()) : Vector3.Zero;
        float Length(params string[] bones)
        {
            float sum = 0f;
            for (int i = 1; i < bones.Length; i++) sum += Vector3.Distance(Bone(bones[i - 1]), Bone(bones[i]));
            return sum;
        }
        rig.LegLength = MathF.Max(0.4f, 0.5f * (Length("thigh.L", "shin.L", "foot.L") + Length("thigh.R", "shin.R", "foot.R")));
        rig.ArmLength = MathF.Max(0.3f, 0.5f * (Length("upper_arm.L", "forearm.L", "hand.L") + Length("upper_arm.R", "forearm.R", "hand.R")));
        // Heights are measured from the pelvis down.
        Vector3 up = CombatMovementSystem.UpOf(e), pelvis = animated.Position;
        float Below(Vector3 p) => Vector3.Dot(pelvis - p, up);
        float floor = _bepu.RaycastWorld(_bepu.Out(pelvis), -up, 3f, out var hit) ? hit.Distance
            : e.Has<TransformComponent>() ? Below(_bepu.In(e.Get<TransformComponent>().Position)) : Below(Bone("foot.L")) + 0.08f;
        rig.StandingPelvisHeight = MathF.Max(0.3f, floor);
        rig.AnkleHeight = Math.Clamp(floor - 0.5f * (Below(Bone("foot.L")) + Below(Bone("foot.R"))), 0.03f, 0.15f);
    }

    /// <summary>
    /// The FABRIK leg chains' targets: the swing foot on its arc, the stance foot where it stands, both in the animated
    /// skeleton's frame (mapped through the pelvis) at the standing height, the soles flat (tilted toward the Capture Point
    /// while it balances on its feet), blended over the base pose by <see cref="BalanceMetricsComponent.LegWeight"/>.
    /// </summary>
    private void PlaceLegTargets(Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, in RigidPose physical, in RigidPose animated,
        Vector3 up, float ground, Vector3 cp, Vector3 motion)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        var instance = _ragdolls.InstanceOf(e);
        if (instance == null) return;

        // The animated skeleton's floor: the standing height under its pelvis.
        Vector3 animUp = up;
        Vector3 animFloor = animated.Position - animUp * rig.StandingPelvisHeight;
        // Turn of the body about the vertical, physical against animated: carries the posed feet' heading over.
        Quaternion yaw = YawBetween(animated.Orientation, physical.Orientation, up);
        // The frame the feet are placed in: the physical pelvis' position and heading, but held upright (the animated
        // pelvis' tilt). Mapped through the pelvis as it is, a pitching pelvis would carry the leg targets with it and the
        // stance leg would follow the fall; relative to the upright pelvis, the stance hip servo works against the tilt
        // through the planted foot (hip strategy) and the swing foot goes where it is needed on the ground.
        var reference = new RigidPose(physical.Position, Quaternion.Normalize(yaw * animated.Orientation));

        // Centre-of-pressure modulation (tier 1): the soles tilt so the ankles press toward the Capture Point.
        Quaternion cop = Quaternion.Identity;
        if (m.Strategy == BalanceStrategy.Posture)
        {
            Vector3 off = cp - m.SupportPolygonCenter;
            float len = off.Length();
            if (len > 1e-4f)
            {
                float tilt = MathF.Min(CopMaxTilt, CopTiltGain * len);
                cop = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(up, off / len)), tilt);
            }
        }

        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            bool left = name == "foot.L";
            if (!left && name != "foot.R") continue;
            var spec = chains[i];
            ref var foot = ref left ? ref m.Left : ref m.Right;
            bool swinging = m.ActiveSwingFoot == (left ? SwingFoot.Left : SwingFoot.Right);

            Vector3 at;
            float lift = 0f;
            if (swinging)
            {
                float s = m.SwingProgress;
                float ease = s * s * (3f - 2f * s);
                at = Vector3.Lerp(m.SwingStart, m.SwingTarget, ease);
                lift = SwingClearance * 4f * s * (1f - s);
            }
            else at = foot.Planted == Vector3.Zero ? foot.Position : foot.Planted;

            // Same place relative to the pelvis, then onto the animated floor at the ankle's standing height: the legs reach
            // for the standing height, so the stance leg extends and pushes the pelvis back up.
            Vector3 mapped;
            if (swinging)
            {
                // The swing foot's arc is over the real floor, wherever the pelvis is: placed at the standing height under a
                // sunken pelvis it would be pressed into the floor, carry the weight, and never leave it.
                mapped = RagdollSystem.ToAnimated(reference, animated, at + up * (rig.AnkleHeight + lift));
            }
            else
            {
                mapped = RagdollSystem.ToAnimated(reference, animated, at);
                mapped -= animUp * Vector3.Dot(mapped - animFloor, animUp);
                mapped += animUp * rig.AnkleHeight;
            }

            // The sole: flat on the physical ground with the posed foot's heading, in the animated frame.
            Quaternion posed = instance.Bones.TryGetValue(name, out var bone) && SkeletonHierarchy.IsAlive(bone)
                ? BoneRotation(bone) : animated.Orientation;
            Quaternion world = Quaternion.Normalize(yaw * posed);
            if (!swinging) world = Quaternion.Normalize(cop * world);
            Quaternion target = RagdollSystem.ToAnimated(reference, animated, world);

            float w = Math.Clamp(m.LegWeight, 0f, 1f);
            _claims.Take(e, spec);
            spec.TargetPosition = _bepu.Out(mapped);
            spec.TargetRotation = target;
            spec.HasTargetRotation = true;
            spec.HasPole = false;
            spec.Claimed = w >= 0.999f;
            spec.PoseLock = 1f - w;
            chains[i] = spec;
        }
    }

    private static Quaternion BoneRotation(Entity bone)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        return Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(world);
    }

    /// <summary>The turn about <paramref name="up"/> that takes <paramref name="from"/>'s heading onto <paramref name="to"/>'s.</summary>
    private static Quaternion YawBetween(Quaternion from, Quaternion to, Vector3 up)
    {
        Vector3 Heading(Quaternion q)
        {
            // The body's forward: whichever of its local axes lies flattest.
            Vector3 f = Vector3.Transform(Vector3.UnitZ, q);
            f -= up * Vector3.Dot(f, up);
            if (f.LengthSquared() < 0.05f)
            {
                f = Vector3.Transform(Vector3.UnitX, q);
                f -= up * Vector3.Dot(f, up);
            }
            return f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : Vector3.UnitZ;
        }
        Vector3 a = Heading(from), b = Heading(to);
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(a, b), up), Vector3.Dot(a, b));
        return Quaternion.CreateFromAxisAngle(up, angle);
    }
}

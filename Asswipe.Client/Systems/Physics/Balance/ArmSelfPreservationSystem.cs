using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Step 3 of the active-ragdoll balance (Physics / -14): what each arm does while the body fights to stay up, by priority.
/// <list type="number">
/// <item><b>Pressing the wound.</b> The existing wound-pressing IK (NerveSystem's clutch, CirculationSystem's press) owns
/// the arm when it holds the hurt part and the pain is over <see cref="WoundPain"/>: its FABRIK target stays, and the spine
/// curls a little toward the injury. The free arm is left for the rest.</item>
/// <item><b>Grabbing.</b> When the Capture Point is beyond a single step's reach, a sphere is swept from the shoulder along
/// the centre of mass' velocity, as far as the arm reaches. On a wall, a rail or a heavy body the hand's FABRIK target goes
/// to the contact, and once the hand is there it holds on: a <c>BallSocket</c> to a body, or a one-body linear servo to a
/// static's point (statics aren't bodies, so a ball socket can't take one). It lets go once the body is steady again, or
/// when the hold pulls harder than <see cref="ArmGrab.MaxGripForce"/>.</item>
/// <item><b>Counter-balance and bracing.</b> Otherwise the hands are thrown opposite the pelvis' spin and the torso lunges
/// toward the fall (the paper's flywheel: upper-body and arm angular momentum widen the Capture Region on smaller
/// pushes); falling, the hands reach for where the body will hit the ground (a ray). Back on balance, they blend back to
/// the pose.</item>
/// </list>
/// Targets go to the rig's FABRIK arm chains, mapped from the physical body into the animated skeleton through the pelvis
/// and blended over the base pose; the curl and the lunge turn the spine and chest bones of the pose. RagdollSystem then
/// solves the chains and drives the shoulder, elbow, wrist, spine and chest <c>AngularServo</c>s from the result.
/// </summary>
public sealed class ArmSelfPreservationSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -14;

    /// <summary>Pain (PainIntensity) over which a hand on the wound stays there.</summary>
    public float WoundPain { get; set; } = 0.3f;
    /// <summary>Spine curl toward the wound (radians) at full pain.</summary>
    public float CurlRadians { get; set; } = 0.3f;
    /// <summary>Radius (m) of the sphere swept for something to grab, and the lightest body worth grabbing (kg).</summary>
    public float GrabProbeRadius { get; set; } = 0.07f;
    public float GrabMinMass { get; set; } = 40f;
    /// <summary>The hand holds on once it is this close to the grab point (m).</summary>
    public float GrabDistance { get; set; } = 0.12f;
    /// <summary>Strongest pull (N) a hand holds before it lets go.</summary>
    public float MaxGripForce { get; set; } = 900f;
    /// <summary>Steady this long (s): the centre of mass slower than <see cref="SteadySpeed"/> m/s with the Capture Point
    /// back over the feet. Then the hand lets go.</summary>
    public float SteadySeconds { get; set; } = 0.3f;
    public float SteadySpeed { get; set; } = 0.35f;
    /// <summary>Counter-balance: hand offset (m) per rad/s of pelvis spin, and the most.</summary>
    public float ArmSwingGain { get; set; } = 0.22f;
    public float ArmSwingMax { get; set; } = 0.4f;
    /// <summary>Counter-balance: hand offset (m) per metre the Capture Point is outside the feet (arms out, Euphoria-style).</summary>
    public float ArmSpreadGain { get; set; } = 0.6f;
    /// <summary>Torso lunge (radians) per metre the Capture Point is off the support's centre, and the most.</summary>
    public float LungeGain { get; set; } = 1.2f;
    public float LungeMax { get; set; } = 0.45f;
    /// <summary>Falling: trunk lean (degrees) past which the hands brace for the ground.</summary>
    public float BraceTilt { get; set; } = 32f;
    /// <summary>Seconds to blend an arm chain onto (or off) the balance's target.</summary>
    public float ArmBlendSeconds { get; set; } = 0.12f;

    /// <summary>Grabs taken by all rigs (tests, debug).</summary>
    public int Grabs { get; private set; }
    /// <summary>Braces started by all rigs (tests, debug).</summary>
    public int Braces { get; private set; }

    private readonly QueryDescription _query = new QueryDescription().WithAll<ActiveRagdollRigComponent, BalanceMetricsComponent, ArmGrabStateComponent>();
    private readonly BalanceChainClaims _claims = new();

    public override void Update(float deltaTime)
    {
        float dt = _bepu.PeekStepTime(deltaTime);
        Core.World.Query(in _query, (Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, ref ArmGrabStateComponent arms) =>
        {
            if (!rig.Balancing || !rig.Bound || m.Strategy is BalanceStrategy.Off or BalanceStrategy.Collapsed)
            {
                Release(ref arms.Left);
                Release(ref arms.Right);
                arms.Left.Task = arms.Right.Task = ArmTask.None;
                arms.Left.Weight = arms.Right.Weight = 0f;
                arms.Lunge = arms.Curl = 0f;
                _claims.Release(e);
                return;
            }
            Step(e, ref rig, ref m, ref arms, dt);
        });
        _claims.Purge();
    }

    private void Step(Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, ref ArmGrabStateComponent arms, float dt)
    {
        if (!_ragdolls.TryGetPoseFrames(e, out var physical, out var animated)) return;
        var instance = _ragdolls.InstanceOf(e);
        if (instance == null) return;
        m.CountFrom(_bepu.OriginFor(e.Get<TransformComponent>().Position));
        Vector3 up = m.Up.LengthSquared() > 0.5f ? m.Up : Vector3.UnitY;
        Vector3 velG = m.CoMVelocity - up * Vector3.Dot(m.CoMVelocity, up);
        float pain = 0f;
        Vector3 wound = Vector3.Zero;
        bool hasWound = false;
        if (e.Has<PainStateComponent>())
        {
            var p = e.Get<PainStateComponent>();
            pain = p.PainIntensity;
            if (p.HasInjuredBody && BodyAlive(p.InjuredBody))
            {
                var pose = _bepu.GetPose(p.InjuredBody);
                wound = _bepu.In(pose.Position) + Vector3.Transform(p.LocalHitPoint, pose.Orientation);
                hasWound = true;
            }
            else if (!string.IsNullOrEmpty(p.ClutchingPart)) { wound = _bepu.In(p.WorldHitPoint); hasWound = true; }
        }
        var clutch = e.Has<NerveComponent>() ? e.Get<NerveComponent>().Clutch : ClutchHands.None;
        // Pain states: a conscious body with no pain grabs and braces; in pain the arms hold the hurt place instead of
        // reaching; unconscious they do nothing at all.
        bool unconscious = e.Has<NerveComponent>() && e.Get<NerveComponent>().Unconscious;
        bool inPain = e.Has<NerveComponent>() && e.Get<NerveComponent>().InPain;
        var chains = e.Has<FabrikChainSourceComponent>() ? e.Get<FabrikChainSourceComponent>().Chains : null;

        bool steady = m.Strategy == BalanceStrategy.Posture && velG.Length() < SteadySpeed;
        bool beyondStep = m.Strategy == BalanceStrategy.Stepping;
        bool falling = m.PelvisTiltAngle > BraceTilt && Vector3.Dot(m.CoMVelocity, up) < -0.2f;

        arms.Curl = 0f;
        for (int side = 0; side < 2; side++)
        {
            bool left = side == 0;
            ref var arm = ref left ? ref arms.Left : ref arms.Right;
            string hand = left ? "hand.L" : "hand.R";
            int chain = FindChain(chains, hand);
            var shoulderJoint = left ? ActiveRagdollJoint.ShoulderL : ActiveRagdollJoint.ShoulderR;
            var handJoint = left ? ActiveRagdollJoint.WristL : ActiveRagdollJoint.WristR;
            if (!rig.TryBody(shoulderJoint, out var shoulderBody) || !rig.TryBody(handJoint, out var handBody)) continue;
            Vector3 shoulder = _bepu.GetLocalPose(shoulderBody).Position;
            Vector3 handAt = _bepu.GetLocalPose(handBody).Position;
            arm.MaxGripForce = MaxGripForce;

            // ---------------------------------------------------------- 1: the wound press keeps its hand
            bool pressing = (clutch & (left ? ClutchHands.Left : ClutchHands.Right)) != 0 && chain >= 0 && chains![chain].Claimed;
            if (unconscious)
            {
                Release(ref arm);
                arm.Task = ArmTask.None;
                arm.Weight = 0f;
                continue;
            }
            if (pressing && (pain > WoundPain || inPain))
            {
                Release(ref arm);
                arm.Task = ArmTask.Wound;
                arm.Weight = 0f;
                arms.Curl = MathF.Max(arms.Curl, CurlRadians * Math.Clamp(pain, 0f, 1f));
                continue;
            }

            if (inPain)
            {
                // In pain: no grabbing or bracing, the arm stays with the hurt place (the clutch above) or hangs.
                Release(ref arm);
                arm.Task = ArmTask.None;
                continue;
            }

            // ---------------------------------------------------------- 2: grab something solid
            if (arm.IsGrabbing)
            {
                bool holds = arm.HasConstraint && _bepu.GripHolds(arm.GrabConstraint);
                float force = holds && dt > 0f ? _bepu.ConstraintImpulse(arm.GrabConstraint) / dt : 0f;
                arm.SteadyTime = steady ? arm.SteadyTime + dt : 0f;
                bool lost = !holds || (!arm.TargetIsStatic && !BodyAlive(arm.TargetBody));
                if (force > arm.MaxGripForce || arm.SteadyTime >= SteadySeconds || lost) Release(ref arm);
                else
                {
                    arm.Task = ArmTask.Grab;
                    if (!arm.TargetIsStatic)
                    {
                        var held = _bepu.GetPose(arm.TargetBody);
                        arm.TargetWorldPoint = held.Position + Vector3.Transform(arm.TargetLocal, held.Orientation).ToDouble();
                    }
                }
            }
            if (!arm.IsGrabbing)
            {
                bool reaching = arm.Task == ArmTask.Grab;
                if (beyondStep && velG.LengthSquared() > 0.04f)
                {
                    Vector3 dir = Vector3.Normalize(velG);
                    if (_bepu.SweepSphere(_bepu.Out(shoulder), GrabProbeRadius, dir, rig.ArmLength, GrabMinMass, _ragdolls.GroupOf(e), out var hit))
                    {
                        arm.Task = ArmTask.Grab;
                        arm.TargetWorldPoint = hit.Point + (hit.Normal * 0.03f).ToDouble();
                        arm.TargetIsStatic = hit.Collidable.Mobility == CollidableMobility.Static;
                        arm.TargetBody = arm.TargetIsStatic ? default : hit.Collidable.BodyHandle;
                        if (!arm.TargetIsStatic)
                        {
                            var other = _bepu.GetPose(arm.TargetBody);
                            arm.TargetLocal = Vector3.Transform((arm.TargetWorldPoint - other.Position).ToFloat(), Quaternion.Inverse(other.Orientation));
                        }
                        reaching = true;
                    }
                    else reaching = false;
                }
                else if (!beyondStep) reaching = false;
                if (!reaching && arm.Task == ArmTask.Grab) arm.Task = ArmTask.None;
                if (reaching && Vector3.Distance(handAt, _bepu.In(arm.TargetWorldPoint)) < GrabDistance)
                {
                    arm.GrabConstraint = arm.TargetIsStatic
                        ? _bepu.TrackGrip(_bepu.AddTether(handBody, Vector3.Zero, arm.TargetWorldPoint, arm.MaxGripForce, 10f))
                        : _bepu.TrackGrip(_bepu.AddGrip(handBody, arm.TargetBody, arm.TargetWorldPoint));
                    arm.HasConstraint = true;
                    arm.IsGrabbing = true;
                    arm.SteadyTime = 0f;
                    arms.Grabs++;
                    Grabs++;
                }
            }

            Vector3 target;
            if (arm.Task == ArmTask.Grab)
            {
                target = _bepu.In(arm.TargetWorldPoint);
            }
            // ---------------------------------------------------------- 3: brace for the ground, or counter-balance
            else if (falling && TryBrace(e, m, up, shoulder, left, out var brace))
            {
                if (arm.Task != ArmTask.Brace) Braces++;
                arm.Task = ArmTask.Brace;
                target = brace;
            }
            else
            {
                // The hands go out opposite the pelvis' spin (centroidal angular momentum against the fall), and out and up
                // the further the Capture Point is outside the feet.
                Vector3 spin = -Vector3.Cross(m.PelvisAngularVelocity, up);
                float swing = MathF.Min(ArmSwingMax, spin.Length() * ArmSwingGain);
                Vector3 outward = Vector3.Normalize(Across(shoulder - physical.Position, up) + up * 0.001f);
                float spread = MathF.Min(ArmSwingMax, m.CaptureError * ArmSpreadGain);
                Vector3 rest = PhysicalOfPosed(instance, hand, physical, animated);
                Vector3 offset = (spin.LengthSquared() > 1e-6f ? Vector3.Normalize(spin) * swing : Vector3.Zero)
                                 + outward * spread + up * (0.6f * (swing + spread));
                if (offset.Length() < 0.03f)
                {
                    arm.Task = ArmTask.None;
                    target = rest;
                }
                else
                {
                    arm.Task = ArmTask.CounterBalance;
                    target = rest + offset;
                }
            }

            bool own = arm.Task is ArmTask.Grab or ArmTask.Brace or ArmTask.CounterBalance;
            arm.Weight = Math.Clamp(arm.Weight + (own ? 1f : -1f) * dt / MathF.Max(0.01f, ArmBlendSeconds), 0f, 1f);
            if (chain >= 0 && arm.Weight > 0.001f)
            {
                var spec = chains![chain];
                _claims.Take(e, spec);
                spec.TargetPosition = _bepu.Out(RagdollSystem.ToAnimated(physical, animated, target));
                spec.HasTargetRotation = false;
                spec.HasPole = false;
                spec.Claimed = arm.Weight >= 0.999f;
                spec.PoseLock = 1f - arm.Weight;
                chains[chain] = spec;
            }
        }

        // ---------------------------------------------------------- the trunk: the lunge (flywheel) and the curl
        arms.Lunge = 0f;
        Vector3 lungeDir = Vector3.Zero;
        if (m.Strategy is BalanceStrategy.Posture or BalanceStrategy.CatchStep)
        {
            Vector3 off = m.CapturePoint - m.SupportPolygonCenter;
            float len = off.Length();
            if (len > 0.02f)
            {
                arms.Lunge = MathF.Min(LungeMax, LungeGain * len);
                lungeDir = off / len;
            }
        }
        Quaternion turn = Quaternion.Identity;
        if (arms.Lunge > 0f)
        {
            arms.LungeAxis = Vector3.Normalize(Vector3.Cross(up, lungeDir));
            turn = Quaternion.CreateFromAxisAngle(arms.LungeAxis, arms.Lunge);
        }
        if (arms.Curl > 0f && hasWound)
        {
            Vector3 toward = Across(wound - physical.Position, up);
            if (toward.LengthSquared() > 1e-4f)
                turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(up, Vector3.Normalize(toward))), arms.Curl) * turn);
        }
        if (turn != Quaternion.Identity) TurnTrunk(instance, physical, animated, turn);
    }

    private static int FindChain(List<FabrikChainSpec>? chains, string effector)
    {
        if (chains == null) return -1;
        for (int i = 0; i < chains.Count; i++) if (chains[i].EndEffectorBone == effector) return i;
        return -1;
    }

    private static Vector3 Across(Vector3 v, Vector3 up) => v - up * Vector3.Dot(v, up);

    private bool BodyAlive(BodyHandle body) => _bepu.Simulation.Bodies.BodyExists(body);

    /// <summary>Where the pose has the hand, carried onto the physical body (same place relative to the pelvis).</summary>
    private Vector3 PhysicalOfPosed(RagdollSystem.RagdollInstance instance, string bone, in RigidPose physical, in RigidPose animated)
    {
        if (!instance.Bones.TryGetValue(bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return physical.Position;
        Vector3 posed = _bepu.In(SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation());
        // Inverse of RagdollSystem.ToAnimated.
        return physical.Position + Vector3.Transform(Vector3.Transform(posed - animated.Position, Quaternion.Inverse(animated.Orientation)), physical.Orientation);
    }

    /// <summary>Falling: where the shoulder's hand meets the ground, along the fall (a ray from the shoulder).</summary>
    private bool TryBrace(Entity e, in BalanceMetricsComponent m, Vector3 up, Vector3 shoulder, bool left, out Vector3 point)
    {
        point = default;
        Vector3 velG = Across(m.CoMVelocity, up);
        Vector3 fall = velG.LengthSquared() > 1e-4f ? Vector3.Normalize(velG) : Vector3.Zero;
        Vector3 dir = Vector3.Normalize(fall * 0.8f - up);
        if (!_bepu.RaycastWorld(_bepu.Out(shoulder), dir, 2.5f, out var hit)) return false;
        point = shoulder + dir * hit.Distance + up * 0.05f;
        return true;
    }

    /// <summary>Turns the pose's spine and chest by <paramref name="turn"/> (physical world), half each, before the IK and
    /// the joint servos read them.</summary>
    private static void TurnTrunk(RagdollSystem.RagdollInstance instance, in RigidPose physical, in RigidPose animated, Quaternion turn)
    {
        // A turn about a physical world axis, as a turn about the animated skeleton's axis.
        Quaternion map = Quaternion.Normalize(animated.Orientation * Quaternion.Inverse(physical.Orientation));
        Quaternion animTurn = Quaternion.Normalize(map * turn * Quaternion.Inverse(map));
        Quaternion half = Quaternion.Slerp(Quaternion.Identity, animTurn, 0.5f);
        if (!instance.Bones.TryGetValue("spine", out var spine) || !SkeletonHierarchy.IsAlive(spine)) return;
        TurnBone(spine, half);
        if (instance.Bones.TryGetValue("chest", out var chest) && SkeletonHierarchy.IsAlive(chest)) TurnBone(chest, half);
        Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(spine, out var parent) ? SkeletonHierarchy.ComputeWorldMatrix(parent) : Matrix4X4<double>.Identity;
        SkeletonHierarchy.PropagateWorldMatrices(spine, parentWorld);
    }

    /// <summary>Turns a bone by a world rotation, about its own pivot (its local rotation, in its parent's frame).</summary>
    private static void TurnBone(Entity bone, Quaternion worldTurn)
    {
        Quaternion parentWorld = SkeletonHierarchy.TryGetParent(bone, out var parent)
            ? BoneColliderMath.ExtractRotation(SkeletonHierarchy.ComputeWorldMatrix(parent))
            : Quaternion.Identity;
        ref var t = ref bone.Get<TransformComponent>();
        t.Rotation = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * worldTurn * parentWorld * t.Rotation);
    }

    private void Release(ref ArmGrab arm)
    {
        if (arm.HasConstraint) _bepu.RemoveGrip(arm.GrabConstraint);
        arm.HasConstraint = false;
        arm.IsGrabbing = false;
        arm.SteadyTime = 0f;
        if (arm.Task == ArmTask.Grab) arm.Task = ArmTask.None;
    }
}

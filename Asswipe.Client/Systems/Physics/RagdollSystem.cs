using System.Numerics;
using Asswipe.Shared.Events.Space;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using Silk.NET.Maths;
using Asswipe.Systems.IK;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Runtime ragdolls for rigs with a <see cref="RagdollComponent"/>, built from their <see cref="RagdollProfilePrototype"/>
/// through <see cref="BepuPhysicsSystem"/>'s body/joint API.
///
/// <para>Nothing is simulated while a rig is <see cref="RagdollMode.Animated"/>: no bodies exist, and hits are resolved
/// analytically against the bone colliders. Bodies are created on demand:</para>
/// <list type="bullet">
/// <item><b>Partial</b>: only the bodies of one chain (e.g. upper arm + forearm, or abdomen + chest) are dynamic, hanging off a
/// kinematic anchor that follows the animated parent bone. Their joint motors pull strongly towards the animated pose, so a
/// hit knocks the limb aside and it recovers by itself; children without bodies keep their animated local pose and follow.</item>
/// <item><b>Active</b>: every body is dynamic; motors track the animated pose with the rig's <see cref="RagdollComponent.Muscle"/>
/// and a balance servo keeps the root upright (Overgrowth-style). The animation keeps running underneath as the target.</item>
/// <item><b>Limp</b>: every body is dynamic with no muscle.</item>
/// </list>
///
/// Order: Physics / -10, before <see cref="BepuPhysicsSystem"/> steps (Physics / 0). It reads the animated bone transforms
/// that AnimationEvaluationSystem committed in Main, drives anchors and motors from them, and RagdollPoseWritebackSystem
/// (PostPhysics / 10, after FABRIK) writes the simulated bodies back into the bones.
/// </summary>
public sealed partial class RagdollSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private FABRIKSolverSystem _fabrik = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -10;

    /// <summary>Joint motor torque per kg of child body at Muscle = 1 (N·m/kg).</summary>
    public float TorquePerKg { get; set; } = 70f;

    /// <summary>Seconds to blend bones onto the bodies when a ragdoll starts.</summary>
    public float BlendInTime { get; set; } = 0.06f;

    /// <summary>Seconds a finished partial reaction takes to hand the limb back to animation.</summary>
    public float PartialBlendOutTime { get; set; } = 0.25f;

    public sealed class BodySlot
    {
        public BoneColliderDefinition Def = null!;
        public Entity Bone;
        public int Parent = -1;
        public float Mass;
        public ColliderBody Body;
        public bool Exists;
        public RagdollJointHandles? Joint;
        /// <summary>Animated (target) collider pose this frame.</summary>
        public ColliderPose Animated;
        public Quaternion AnimatedBoneRotation;
        /// <summary>Velocity sampled last frame (impact detection); unset until the body has existed for a frame.</summary>
        public Vector3 PrevVelocity;
        public bool HasPrev;
        public float ImpactCooldown;
        /// <summary>Seconds before this body can report another touch (<see cref="BodyContactEvent"/>).</summary>
        public float ContactCooldown;
        /// <summary>Seconds left of the slack after a limb impact (its muscle eases back in).</summary>
        public float SlackTime;
        /// <summary>Relaxed orientation of the body in its parent body's frame (the tension's target).</summary>
        public Quaternion NeutralRelative = Quaternion.Identity;
        /// <summary>Motor target the animation tracking set this frame (the balance controller blends from it).</summary>
        public Quaternion LastMotorTarget = Quaternion.Identity;
        public Quaternion MotorStart = Quaternion.Identity;
        /// <summary>The <see cref="ActiveRagdollJoint"/> this body is the child of (-1: not one the balance drives).</summary>
        public Limb? Limb;
        public int ActiveJoint = -1;
    }

    public sealed class RagdollInstance
    {
        public Entity Rig;
        internal bool ReducedPassive;
        /// <summary>Per slot: the slots its body does not collide with (see SelfCollisionMasks).</summary>
        public ulong[] IgnoreMasks = Array.Empty<ulong>();
        public RagdollProfilePrototype Profile = null!;
        public int Group;
        public readonly Dictionary<string, Entity> Bones = new(StringComparer.Ordinal);
        public readonly List<BodySlot> Slots = new();
        public readonly Dictionary<string, int> SlotByBone = new(StringComparer.Ordinal);
        /// <summary>Slots simulated as dynamic bodies in Partial mode.</summary>
        public readonly HashSet<int> PartialSet = new();
        public RagdollMode BuiltMode = RagdollMode.Animated;
        public VerletRagdoll? Verlet;
        public ConstraintHandle? Balance;
        public int RootSlot = -1;
        /// <summary>Seconds this limp body has lain still, and what pushed on it when it fell asleep (see RagdollSystem.Rest).</summary>
        public float MotorBlend = 1f;
        public float StillTime;
        public Vector3 RestPush;
        public bool RestPushValid;
        public bool WritebackSkipped;
        public bool HasWrittenOnce;
        public uint WritebackVersion;
        /// <summary>Slot index of each bone entity, and the pose last written to the bones (RagdollPoseWritebackSystem).</summary>
        public readonly Dictionary<Entity, int> SlotByEntity = new();
        public readonly WrittenPose Written = new();
        /// <summary>Physics time stepped since the last update (for gravity compensation in impact detection).</summary>
        public float LastStepTime;

        /// <summary>A hit the surface is still stopping (see Rebound): its normal, the body's speed into it and the time left to stop.</summary>
        public Vector3 ReboundNormal;
        public float ReboundInto;
        public float ReboundTimeLeft;
        /// <summary>Seconds since a part of it was last in the sea.</summary>
        public float DryFor = 1f;
        /// <summary>Standing balance controller (SIMBICON stepping, capture point strategies); null until first used.</summary>

        public int DynamicBodyCount
        {
            get
            {
                int n = 0;
                foreach (var s in Slots) if (s.Exists && !s.Body.Kinematic) n++;
                return n;
            }
        }
    }

    private readonly Dictionary<Entity, RagdollInstance> _instances = new();
    private readonly List<Entity> _dead = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly QueryDescription _query = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private readonly QueryDescription _cameraQuery = new QueryDescription().WithAll<CameraComponent, TransformComponent>();
    private readonly List<(Entity Rig, RagdollInstance Instance, Vector3 Gravity, float Muscle, float Balance, float PoseMatch, float StepDt)> _verletBatch = new();
    private readonly List<(Entity Rig, double DistSq)> _lodCandidates = new();
    private readonly HashSet<Entity> _heroBepuSet = new();
    private int _restFrame;

    /// <summary>
    /// When true (default), excess/distant ragdolls beyond <see cref="HeroBepuBudget"/> run on the lightweight
    /// parallel Verlet point-stick solver while the nearest hero ragdolls keep full articulated Bepu rigid bodies.
    /// </summary>
    public bool UseVerletRagdolls { get; set; } = true;

    /// <summary>Maximum number of nearest active/limp ragdolls kept on full articulated BepuPhysics simultaneously.</summary>
    public int HeroBepuBudget { get; set; } = 4;

    /// <summary>True when this ragdoll skipped bone pose writeback this frame (sleeping or distance-staggered), so skinning can reuse its cached palette.</summary>
    public bool IsWritebackSkipped(Entity rig) => _instances.TryGetValue(rig, out var inst) && inst.WritebackSkipped;

    /// <summary>Monotonic counter incremented each time this ragdoll's bones are written back to transforms.</summary>
    public uint WritebackVersionOf(Entity rig) => _instances.TryGetValue(rig, out var inst) ? inst.WritebackVersion : 0u;

    private bool ShouldUseVerlet(Entity rig, in RagdollComponent ragdoll) =>
        UseVerletRagdolls && !ragdoll.HoldRoot && !_heroBepuSet.Contains(rig) &&
        ragdoll.Mode is RagdollMode.Limp or RagdollMode.Active;

    public IReadOnlyDictionary<Entity, RagdollInstance> Instances => _instances;

    /// <summary>Head and neck impacts hurt this much more.</summary>
    public float HeadImpactMultiplier { get; set; } = 1.5f;

    /// <summary>Maximum speculative contact margin (m) for ragdoll bones (0.15 m stops tunneling up to ~9 m/s at 60 Hz without inflating 20 m AABBs over 1 m planet meshes).</summary>
    public const float FastContactMargin = 0.15f;

    /// <summary>Seconds before the same body can register another impact.</summary>
    public float ImpactCooldown { get; set; } = 0.25f;

    /// <summary>Share of the damage of the other bodies hitting in the same frame added to the hardest hit.</summary>
    public float SpreadImpactShare { get; set; } = 0.25f;

    /// <summary>Last impacts (tests, console).</summary>
    public readonly List<RagdollImpactEvent> RecentImpacts = new();

    private readonly List<RagdollImpactEvent> _pendingImpacts = new();

    /// <summary>Slowest speed (m/s, into the surface) at which a body part touching something is reported, however little it hurts.</summary>
    public float ContactMinSpeed { get; set; } = 0.8f;

    private readonly List<BodyContactEvent> _pendingContacts = new();
    private readonly List<BodyContactEvent> _rigContacts = new();

    /// <summary>Dynamic ragdoll bodies physics works on right now (all rigs, without the ones that sleep).</summary>
    public int TotalDynamicBodies { get; private set; }

    private void ComputeHeroBepuBudget()
    {
        _heroBepuSet.Clear();
        if (!UseVerletRagdolls || HeroBepuBudget <= 0) return;

        // Find active camera or player-controlled character position for distance ranking.
        Vector3D<double> focus = Vector3D<double>.Zero;
        bool hasFocus = false;
        Core.World.Query(in _cameraQuery, (ref CameraComponent cam, ref TransformComponent t) =>
        {
            if (cam.IsActive) { focus = t.Position; hasFocus = true; }
        });

        _lodCandidates.Clear();
        Core.World.Query(in _query, (Entity rig, ref RagdollComponent r, ref TransformComponent t) =>
        {
            if (r.Mode is not (RagdollMode.Active or RagdollMode.Limp) || r.HoldRoot) return;
            if (r.Asleep) return; // sleeping ragdolls don't consume a hero slot
            bool isPlayer = rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().PlayerControlled;
            // Prioritize player, then stumbling active ragdolls near camera, then closest limp ragdolls.
            double d2 = isPlayer ? -1e9 : (hasFocus ? (t.Position - focus).LengthSquared : 0.0);
            if (!isPlayer && r.Mode == RagdollMode.Active && r.Balance > 0.01f) d2 *= 0.5;
            _lodCandidates.Add((rig, d2));
        });

        int effectiveBudget = _lodCandidates.Count > 80 ? Math.Min(HeroBepuBudget, 1)
            : (_lodCandidates.Count > 32 ? Math.Min(HeroBepuBudget, 2) : HeroBepuBudget);
        if (_lodCandidates.Count <= effectiveBudget)
        {
            for (int i = 0; i < _lodCandidates.Count; i++) _heroBepuSet.Add(_lodCandidates[i].Rig);
            return;
        }

        _lodCandidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        for (int i = 0; i < effectiveBudget; i++) _heroBepuSet.Add(_lodCandidates[i].Rig);
    }

    public override void Update(float deltaTime)
    {
        _restFrame++;
        PurgeDead();
        ComputeHeroBepuBudget();
        int dynamicBodies = 0;
        _verletBatch.Clear();

        Core.World.Query(in _query, (Entity rig, ref RagdollComponent ragdoll) =>
        {
            _instances.TryGetValue(rig, out var instance);
            if (ragdoll.Mode == RagdollMode.Animated && instance == null)
                return; // the common case costs one dictionary lookup

            ragdoll.ModeTime += deltaTime;

            if (instance == null)
            {
                // In large crowd battles, skip spawning temporary Partial Bepu ragdoll bodies for distant NPCs (> 10 m)
                // so mass gunfire doesn't spike BepuPhysics with 100+ short-lived rigid bodies (knockdowns still use parallel Verlet!).
                if (ragdoll.Mode == RagdollMode.Partial && (_instances.Count > 12 || dynamicBodies >= 34) &&
                    !(rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().PlayerControlled) &&
                    (rig.Get<TransformComponent>().Position - Asswipe.Client.Context.RenderFrameContext.Eye).LengthSquared > 10.0 * 10.0)
                {
                    ragdoll.Mode = RagdollMode.Animated;
                    ragdoll.PhysicsWeight = 0f;
                    return;
                }
                instance = CreateInstance(rig, ragdoll);
                if (instance == null)
                {
                    ragdoll.Mode = RagdollMode.Animated;
                    ragdoll.PhysicsWeight = 0f;
                    return;
                }
            }

            if (StaysAsleep(rig, instance, ref ragdoll)) return;
            bool active = ragdoll.Mode == RagdollMode.Active;
            bool useVerlet = ShouldUseVerlet(rig, in ragdoll);
            bool verletStepThisFrame = true;
            int verletStride = 1;
            if (useVerlet && instance.Verlet != null)
            {
                double vDistSq = (instance.Verlet.RootWorldPosition - Asswipe.Client.Context.RenderFrameContext.Eye).LengthSquared;
                verletStride = _instances.Count > 40
                    ? (vDistSq <= 7.0 * 7.0 ? 1 : (vDistSq <= 14.0 * 14.0 ? 2 : 4))
                    : (vDistSq > 16.0 * 16.0 ? 2 : 1);
                verletStepThisFrame = verletStride == 1 || ((rig.Id + _restFrame) % verletStride) == 0;
            }
            bool needAnimRead = !(useVerlet && instance.Verlet != null && (!active || !verletStepThisFrame));
            bool sample = needAnimRead && (!active || !_evaluation.Deferred(rig) || instance.BuiltMode != RagdollMode.Active);
            float period = active ? _evaluation.PresentationPeriod(rig) : 0f;
            if (sample)
            {
                // Never feed last frame's physical writeback into the animation motors.
                if (active && !useVerlet && rig.Has<ActiveRagdollRigComponent>() && rig.Get<ActiveRagdollRigComponent>().Balancing)
                    _fabrik.SolveRig(rig);
                ReadAnimatedPoses(instance);
                if (period > 0f)
                    foreach (var slot in instance.Slots) slot.MotorStart = slot.LastMotorTarget;
                instance.MotorBlend = 0f;
            }
            instance.MotorBlend = period > 0f ? Math.Min(1f, instance.MotorBlend + deltaTime / period) : 1f;

            // Partial reactions time out, then blend back to animation before their bodies go away.
            if (ragdoll.Mode == RagdollMode.Partial)
            {
                ragdoll.PartialTimeLeft -= deltaTime;
                if (ragdoll.PartialTimeLeft <= 0f)
                {
                    ragdoll.PhysicsWeight -= deltaTime / MathF.Max(0.01f, PartialBlendOutTime);
                    if (ragdoll.PhysicsWeight <= 0f)
                    {
                        ragdoll.Mode = RagdollMode.Animated;
                        ragdoll.PhysicsWeight = 0f;
                        instance.PartialSet.Clear();
                    }
                }
                else
                {
                    ragdoll.PhysicsWeight = MathF.Min(1f, ragdoll.PhysicsWeight + deltaTime / MathF.Max(0.001f, BlendInTime));
                }
            }
            else if (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp)
            {
                ragdoll.PhysicsWeight = MathF.Min(1f, ragdoll.PhysicsWeight + deltaTime / MathF.Max(0.001f, BlendInTime));
            }
            else
            {
                ragdoll.PhysicsWeight = 0f;
            }

            if (ragdoll.Mode == RagdollMode.Animated)
            {
                ragdoll.HasRootBody = false;
                DestroyInstance(instance);
                return;
            }

            // Crowd LOD path: parallel Verlet point-stick ragdoll for distant/excess characters.
            if (useVerlet)
            {
                if (instance.Verlet == null)
                {
                    Vector3D<double>[]? handoffHeads = null;
                    Quaternion[]? handoffRots = null;
                    Vector3[]? handoffVel = null;
                    if (instance.BuiltMode != RagdollMode.Animated)
                    {
                        int count = instance.Slots.Count;
                        handoffHeads = new Vector3D<double>[count];
                        handoffRots = new Quaternion[count];
                        handoffVel = new Vector3[count];
                        for (int i = 0; i < count; i++)
                        {
                            var s = instance.Slots[i];
                            if (s.Exists)
                            {
                                var bp = _bepu.GetPose(s.Body.Handle);
                                BoneColliderMath.BoneFromColliderPose(new ColliderPose(bp.Position, bp.Orientation), s.Def,
                                    out handoffHeads[i], out handoffRots[i]);
                                handoffVel[i] = _bepu.GetVelocity(s.Body.Handle).Linear;
                            }
                            else
                            {
                                BoneColliderMath.BoneFromColliderPose(s.Animated, s.Def, out handoffHeads[i], out handoffRots[i]);
                                handoffVel[i] = Vector3.Zero;
                            }
                        }
                        DestroyBodies(instance);
                    }
                    instance.Verlet = new VerletRagdoll(instance.Slots, instance.RootSlot, handoffHeads, handoffRots, handoffVel);
                }
                var v = instance.Verlet;
                if (sample && active) v.CaptureAnimatedTargets(instance.Slots);
                bool vDead = rig.Has<DeadComponent>();
                if (vDead) ragdoll.Consciousness = 0f;
                float muscle = ragdoll.EffectiveMuscle(vDead);
                float balance = active ? Math.Clamp(ragdoll.Balance, 0f, 1f) : 0f;
                float poseMatch = active ? Math.Clamp(ragdoll.PoseMatch, 0f, 1f) : 0f;
                Vector3D<double> rootWorld = v.RootWorldPosition;
                // Tiered crowd Verlet stepping cadence (60/30/15 Hz by distance) with capped dt.
                if (verletStepThisFrame)
                {
                    Vector3 gravity = _bepu.GravityAt(rootWorld);
                    UpdateVerletGround(v, rootWorld, gravity);
                    float stepDt = MathF.Min(deltaTime * verletStride, 1f / 25f);
                    _verletBatch.Add((rig, instance, gravity, muscle, balance, poseMatch, stepDt));
                }
                ragdoll.RootBodyPosition = rootWorld;
                ragdoll.HasRootBody = true;
                ragdoll.Asleep = v.Asleep;
                instance.BuiltMode = ragdoll.Mode;
                return;
            }
            // Promoting from Verlet back to Hero Bepu: seed BOTH slot.Animated and slot.AnimatedBoneRotation
            // from Verlet poses so Reconcile builds exact anatomical joint pivots with zero offset mismatch!
            VerletRagdoll? promotedFrom = null;
            if (instance.Verlet != null)
            {
                promotedFrom = instance.Verlet;
                for (int i = 0; i < instance.Slots.Count; i++)
                {
                    if (promotedFrom.TryGetColliderPose(i, out var c, out var q) && promotedFrom.TryGetBonePose(i, out _, out var boneRot))
                    {
                        instance.Slots[i].Animated = new ColliderPose(c, q);
                        instance.Slots[i].AnimatedBoneRotation = boneRot;
                    }
                }
                instance.Verlet = null;
            }

            if (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp && instance.RootSlot >= 0 && instance.Slots[instance.RootSlot].Exists)
            {
                ragdoll.RootBodyPosition = _bepu.GetPose(instance.Slots[instance.RootSlot].Body.Handle).Position;
                ragdoll.HasRootBody = true;
            }
            else ragdoll.HasRootBody = false;

            Reconcile(instance, ragdoll);
            if (promotedFrom != null)
            {
                for (int i = 0; i < instance.Slots.Count; i++)
                {
                    var s = instance.Slots[i];
                    if (s.Exists && !s.Body.Kinematic)
                    {
                        Vector3 vProm = promotedFrom.GetSlotVelocity(i);
                        float spdSq = vProm.LengthSquared();
                        if (!float.IsFinite(spdSq)) vProm = Vector3.Zero;
                        else if (spdSq > 20f * 20f) vProm *= 20f / MathF.Sqrt(spdSq);
                        _bepu.SetVelocity(s.Body.Handle, new BodyVelocity(vProm, Vector3.Zero));
                    }
                }
            }
            EnforceJointCohesion(instance);
            BindActiveRig(rig, instance);
            bool dead = rig.Has<DeadComponent>();
            if (dead) ragdoll.Consciousness = 0f;
            Vector3 rebound = TakeRebound(instance, ragdoll, deltaTime);
            DetectSlap(instance, ragdoll, deltaTime);
            DetectImpacts(instance, ragdoll, deltaTime);
            if (rebound != Vector3.Zero) AddVelocity(instance, rebound);
            float step = _bepu.PeekStepTime(deltaTime);
            if (!LiesStill(instance, ragdoll, deltaTime)) DriveBodies(instance, ragdoll, step, dead);
            instance.LastStepTime = step;
            dynamicBodies += instance.DynamicBodyCount;
        });

        // Step all Verlet point-stick ragdolls in parallel across CPU cores.
        if (_verletBatch.Count > 0)
        {
            if (_verletBatch.Count > 1)
            {
                Parallel.For(0, _verletBatch.Count, i =>
                {
                    var item = _verletBatch[i];
                    item.Instance.Verlet!.Step(item.StepDt, item.Gravity, item.Muscle, item.Balance, item.PoseMatch);
                });
            }
            else
            {
                var item = _verletBatch[0];
                item.Instance.Verlet!.Step(item.StepDt, item.Gravity, item.Muscle, item.Balance, item.PoseMatch);
            }

            for (int i = 0; i < _verletBatch.Count; i++)
            {
                var item = _verletBatch[i];
                if (!SkeletonHierarchy.IsAlive(item.Rig) || !item.Rig.Has<RagdollComponent>()) continue;
                ref var r = ref item.Rig.Get<RagdollComponent>();
                r.RootBodyPosition = item.Instance.Verlet!.RootWorldPosition;
                r.HasRootBody = true;
                r.Asleep = item.Instance.Verlet.Asleep;
            }
        }

        TotalDynamicBodies = dynamicBodies;
        UpdateProxies(deltaTime);
        FlushPendingImpulses();
        FlushSurfaceImpacts();

        // Raised outside the query: damage handlers add components (structural changes).
        for (int i = 0; i < _pendingImpacts.Count; i++)
        {
            var impact = _pendingImpacts[i];
            RecentImpacts.Add(impact);
            if (RecentImpacts.Count > 32) RecentImpacts.RemoveAt(0);
            EventBus.Send(ref impact);
        }
        _pendingImpacts.Clear();

        for (int i = 0; i < _pendingContacts.Count; i++)
        {
            var contact = _pendingContacts[i];
            EventBus.Send(ref contact);
        }
        _pendingContacts.Clear();
    }

    private readonly List<(Entity Rig, string Bone, Vector3 Impulse, Vector3D<double> Point, int FramesLeft)> _pendingImpulses = new();

    /// <summary>
    /// Like <see cref="ApplyImpulse"/>, but if the body is about to exist (a partial chain or knockdown requested this frame,
    /// whose bodies are created in this system's next update) the impulse waits for it, for a few frames at most.
    /// </summary>
    public void QueueImpulse(Entity rig, string bone, Vector3 impulse, Vector3D<double> worldPoint)
    {
        if (!ApplyImpulse(rig, bone, impulse, worldPoint))
            _pendingImpulses.Add((rig, bone, impulse, worldPoint, 3));
    }

    private readonly List<(Entity Rig, Vector3 Velocity, Vector3 AngularVelocity, int FramesLeft)> _pendingVelocities = new();

    /// <summary>
    /// Gives every dynamic body of the rig this linear (and optional rigid-body angular) velocity so a character that was
    /// moving or spinning (e.g., mid air-roll) when it went ragdoll keeps its full linear + angular momentum.
    /// Waits a few frames for bodies that are about to be created.
    /// </summary>
    public void QueueVelocity(Entity rig, Vector3 velocity, Vector3 angularVelocity = default)
    {
        if (!SetVelocity(rig, velocity, angularVelocity)) _pendingVelocities.Add((rig, velocity, angularVelocity, 4));
    }

    private void UpdateVerletGround(VerletRagdoll v, in Vector3D<double> rootWorld, Vector3 gravity)
    {
        if (v.HasGround && v.GroundProbeCooldown > 0 && (rootWorld - v.LastGroundProbeRoot).LengthSquared < 0.0625)
        {
            v.GroundProbeCooldown--;
            return;
        }
        v.GroundProbeCooldown = 6;
        v.LastGroundProbeRoot = rootWorld;
        Vector3 up = gravity.LengthSquared() > 1e-4f ? Vector3.Normalize(-gravity) : Vector3.UnitY;
        var origin = rootWorld + (up * 1.2f).ToDouble();
        if (Core.WorldQuery.RaycastWorld(origin, -up, 4.0f, out var hit))
        {
            Vector3D<double> gp = origin - (up * hit.Distance).ToDouble();
            v.GroundPoint = (gp - v.Origin).ToFloat();
            v.GroundNormal = hit.Normal.LengthSquared() > 1e-4f ? Vector3.Normalize(hit.Normal) : up;
            v.HasGround = true;
        }
        else
        {
            v.HasGround = false;
        }

        // Horizontal wall probe along travel direction so distant Verlet ragdolls don't clip through walls.
        Vector3 vel = v.RootVelocity;
        Vector3 horiz = vel - up * Vector3.Dot(vel, up);
        float speed = horiz.Length();
        if (speed > 0.35f)
        {
            Vector3 dir = horiz / speed;
            if (Core.WorldQuery.RaycastWorld(rootWorld, dir, 0.9f, out var wallHit) && MathF.Abs(Vector3.Dot(wallHit.Normal, up)) < 0.6f)
            {
                Vector3D<double> wp = rootWorld + (dir * wallHit.Distance).ToDouble();
                v.WallPoint = (wp - v.Origin).ToFloat();
                v.WallNormal = Vector3.Normalize(wallHit.Normal);
                v.HasWall = true;
            }
            else v.HasWall = false;
        }
        else v.HasWall = false;
    }

    private bool SetVelocity(Entity rig, Vector3 velocity, Vector3 angularVelocity = default)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        if (instance.Verlet is { } verlet)
        {
            verlet.SetVelocity(velocity, angularVelocity);
            return true;
        }
        bool hasSpin = angularVelocity.LengthSquared() > 1e-4f;
        Vector3D<double> com = Vector3D<double>.Zero;
        if (hasSpin)
        {
            double totalMass = 0.0;
            foreach (var s in instance.Slots)
            {
                if (!s.Exists || s.Body.Kinematic || s.Mass <= 0f) continue;
                com += _bepu.GetPose(s.Body.Handle).Position * (double)s.Mass;
                totalMass += s.Mass;
            }
            if (totalMass > 1e-5) com /= totalMass;
        }
        bool any = false;
        foreach (var s in instance.Slots)
        {
            if (!s.Exists || s.Body.Kinematic) continue;
            Vector3 v = velocity;
            if (hasSpin)
            {
                Vector3 r = (_bepu.GetPose(s.Body.Handle).Position - com).ToFloat();
                v += Vector3.Cross(angularVelocity, r);
            }
            _bepu.SetVelocity(s.Body.Handle, new BodyVelocity(v, angularVelocity));
            s.PrevVelocity = v;
            any = true;
        }
        return any;
    }

    private readonly List<(Entity Rig, Vector3 Impulse, int FramesLeft)> _pendingLimbImpacts = new();

    /// <summary>Upper-limb spin (rad/s) per m/s of whole-body speed the impact gives (arms thrown with it, legs swept against it).</summary>
    public float LimbImpactSpin { get; set; } = 5f;
    /// <summary>Cap on the spin a single impact adds to a limb (rad/s).</summary>
    public float LimbImpactMaxSpin { get; set; } = 20f;
    /// <summary>Seconds a thrown limb's muscles let it go (they ease back in over this), so an active ragdoll's motors don't cancel the throw.</summary>
    public float LimbImpactSlack { get; set; } = 0.35f;
    /// <summary>Random spread of each limb's spin (0.35 = 65%..135%, and a tilt of the axis).</summary>
    public float LimbImpactRandomness { get; set; } = 0.35f;

    /// <summary>
    /// The limb side of a body blow (an explosion, a launch, a knockdown punch): besides the push on the body, the shoulders
    /// and hips get a turn, so the arms fly back with the blow while the legs, whose feet were holding the ground, swing the
    /// other way, each a little differently. <paramref name="impulse"/> is the blow (N·s, world). Waits a few frames for
    /// bodies that are about to be created.
    /// </summary>
    public void QueueLimbImpact(Entity rig, Vector3 impulse)
    {
        if (impulse.LengthSquared() < 1e-6f) return;
        if (!ApplyLimbImpact(rig, impulse)) _pendingLimbImpacts.Add((rig, impulse, 3));
    }

    /// <summary>Last limb spins given (bone, rad/s) for tests.</summary>
    public readonly List<(string Bone, Vector3 Spin)> LastLimbSpins = new();

    private bool ApplyLimbImpact(Entity rig, Vector3 impulse)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        float magnitude = impulse.Length();
        Vector3 dir = impulse / magnitude;
        float bodySpeed = magnitude / MathF.Max(1f, instance.Profile.TotalMass);
        bool any = false;
        LastLimbSpins.Clear();
        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var upper = instance.Slots[i];
            bool arm = upper.Def.Zone == HitZone.UpperArm, leg = upper.Def.Zone == HitZone.UpperLeg;
            if ((!arm && !leg) || !upper.Exists || upper.Body.Kinematic) continue;
            any = true;
            var pose = _bepu.GetLocalPose(upper.Body.Handle);
            Vector3 pivot = SkeletonHierarchy.IsAlive(upper.Bone) ? _bepu.In(upper.Bone.Get<TransformComponent>().WorldMatrix.GetTranslation()) : pose.Position;
            Vector3 along = pose.Position - pivot; // shoulder/hip toward the limb
            if (along.LengthSquared() < 1e-6f) along = Vector3.Transform(Vector3.UnitY, pose.Orientation);
            along = Vector3.Normalize(along);
            // The far end should move with the blow (arms) or against it (legs: the body goes, the feet stay).
            Vector3 want = arm ? dir : -dir;
            Vector3 axis = Vector3.Cross(along, want);
            if (axis.LengthSquared() < 1e-4f) continue; // limb already along the blow: nothing to swing
            float r = LimbImpactRandomness;
            float scale = 1f + (Random.Shared.NextSingle() * 2f - 1f) * r;
            axis = Vector3.Normalize(axis + new Vector3(Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f) * r);
            float spin = bodySpeed * LimbImpactSpin * scale;
            if (arm && upper.Parent >= 0 && instance.Slots[upper.Parent].Exists)
            {
                // The blow landed on the trunk, which now outruns the arm hanging off it (the arm would trail, as if
                // thrown forward): the turn first lets the hand keep up with the shoulder, then adds the throw.
                Vector3 trunk = _bepu.GetVelocity(instance.Slots[upper.Parent].Body.Handle).Linear;
                Vector3 own = _bepu.GetVelocity(upper.Body.Handle).Linear;
                float catchUp = MathF.Max(0f, Vector3.Dot(trunk - own, dir));
                float armLength = MathF.Max(0.2f, 3.6f * (pose.Position - pivot).Length()); // shoulder to hand, roughly
                spin = (catchUp + bodySpeed * LimbImpactSpin * scale * armLength) / armLength;
            }
            spin = MathF.Min(LimbImpactMaxSpin, spin);
            Vector3 omega = axis * spin;
            if (leg)
            {
                // The legs: a turn against the pelvis (equal and opposite, so the blow's momentum stays the body's: the
                // feet were holding the ground, the body goes and they swing through).
                BodyHandle? parentBody = upper.Parent >= 0 && instance.Slots[upper.Parent].Exists && !instance.Slots[upper.Parent].Body.Kinematic
                    ? instance.Slots[upper.Parent].Body.Handle : null;
                _bepu.ChangeRelativeSpin(parentBody, upper.Body.Handle, axis, spin);
            }
            else
            {
                // The arms are thrown with the blow: the upper arm turns about the shoulder and the forearm goes round with it.
                _bepu.AddVelocity(upper.Body.Handle, Vector3.Cross(omega, pose.Position - pivot), omega);
                for (int k = 0; k < instance.Slots.Count; k++)
                {
                    var lower = instance.Slots[k];
                    if (lower.Parent != i || !lower.Exists || lower.Body.Kinematic) continue;
                    var lp = _bepu.GetLocalPose(lower.Body.Handle).Position;
                    _bepu.AddVelocity(lower.Body.Handle, Vector3.Cross(omega, lp - pivot), omega);
                }
            }
            LastLimbSpins.Add((upper.Def.Bone, omega));
            upper.SlackTime = LimbImpactSlack;
            foreach (var lower in instance.Slots)
                if (lower.Parent == i) lower.SlackTime = LimbImpactSlack;
        }
        return any;
    }

    private void FlushPendingImpulses()
    {

        // Oldest first, so a later request (a hit's push) wins over an earlier one (the momentum kept on going ragdoll).
        int kept = 0;
        for (int i = 0; i < _pendingVelocities.Count; i++)
        {
            var p = _pendingVelocities[i];
            if (SetVelocity(p.Rig, p.Velocity, p.AngularVelocity) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig)) continue;
            _pendingVelocities[kept++] = p with { FramesLeft = p.FramesLeft - 1 };
        }
        _pendingVelocities.RemoveRange(kept, _pendingVelocities.Count - kept);

        for (int i = _pendingImpulses.Count - 1; i >= 0; i--)
        {
            var p = _pendingImpulses[i];
            if (ApplyImpulse(p.Rig, p.Bone, p.Impulse, p.Point) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig))
                _pendingImpulses.RemoveAt(i);
            else
                _pendingImpulses[i] = p with { FramesLeft = p.FramesLeft - 1 };
        }

        // Last: the velocities above set whole bodies' motion, the limb spin goes on top.
        for (int i = _pendingLimbImpacts.Count - 1; i >= 0; i--)
        {
            var p = _pendingLimbImpacts[i];
            if (ApplyLimbImpact(p.Rig, p.Impulse) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig))
                _pendingLimbImpacts.RemoveAt(i);
            else
                _pendingLimbImpacts[i] = p with { FramesLeft = p.FramesLeft - 1 };
        }
    }

    /// <summary>Rigs currently in <paramref name="mode"/> (requested this frame or already simulated).</summary>
    public int CountInMode(RagdollMode mode)
    {
        int n = 0;
        Core.World.Query(in _query, (ref RagdollComponent r) => { if (r.Mode == mode) n++; });
        return n;
    }

    /// <summary>Whole-body mass-weighted Center of Mass velocity (m/s, world), falling back to root body if needed.</summary>
    public Vector3 CenterOfMassVelocity(Entity rig)
    {
        if (TryGetCenterOfMassWorld(rig, out _, out var vel, out _)) return vel;
        return RootBodyVelocity(rig);
    }

    /// <summary>Whole-body mass-weighted Center of Mass linear speed (m/s).</summary>
    public float CenterOfMassSpeed(Entity rig) => CenterOfMassVelocity(rig).Length();

    /// <summary>Linear speed of the simulated root body (pelvis), 0 when none.</summary>
    public float RootBodySpeed(Entity rig)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return 0f;
        if (instance.Verlet is { } v) return v.RootVelocity.Length();
        if (instance.RootSlot < 0) return 0f;
        var s = instance.Slots[instance.RootSlot];
        return s.Exists ? _bepu.GetVelocity(s.Body.Handle).Linear.Length() : 0f;
    }

    /// <summary>Velocity of the simulated root body (m/s, world); zero when it has none.</summary>
    public Vector3 RootBodyVelocity(Entity rig)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return Vector3.Zero;
        if (instance.Verlet is { } v) return v.RootVelocity;
        if (instance.RootSlot < 0) return Vector3.Zero;
        var s = instance.Slots[instance.RootSlot];
        return s.Exists ? _bepu.GetVelocity(s.Body.Handle).Linear : Vector3.Zero;
    }

    /// <summary>The body's whole mass (kg) by its ragdoll profile; 0 when it has none.</summary>
    public float TotalMassOf(Entity rig)
    {
        if (!rig.Has<RagdollComponent>()) return 0f;
        var r = rig.Get<RagdollComponent>();
        var profile = r.Profile.IsValid ? Proto.TryIndex<RagdollProfilePrototype>(r.Profile.Id!) : null;
        return profile?.TotalMass ?? 0f;
    }

    /// <summary>Dynamic bodies a mode would need on <paramref name="rig"/> (whole profile, or a chain).</summary>
    public int BodiesFor(Entity rig, int chainDepth = -1)
    {
        if (!rig.Has<RagdollComponent>()) return 0;
        var r = rig.Get<RagdollComponent>();
        var profile = r.Profile.IsValid ? Proto.TryIndex<RagdollProfilePrototype>(r.Profile.Id!) : null;
        if (profile == null) return 0;
        return chainDepth < 0 ? profile.Bodies.Count : Math.Min(profile.Bodies.Count, chainDepth + 1);
    }

    // =========================================================================================================
    // Public API (hit reactions, console, gameplay)
    // =========================================================================================================

    /// <summary>Switches the whole rig to an active (muscled) ragdoll.</summary>
    public bool EnterActive(Entity rig, float? muscle = null)
    {
        if (!TryGetRagdoll(rig, out var ragdoll)) return false;
        ref var r = ref rig.Get<RagdollComponent>();
        if (muscle is { } m) r.Muscle = Math.Clamp(m, 0f, 1f);
        SetMode(ref r, RagdollMode.Active);
        return true;
    }

    public bool EnterLimp(Entity rig)
    {
        if (!TryGetRagdoll(rig, out _)) return false;
        SetMode(ref rig.Get<RagdollComponent>(), RagdollMode.Limp);
        return true;
    }

    /// <summary>
    /// Simulates the chain from the collider on <paramref name="bone"/> (or its nearest ancestor with one) up
    /// <paramref name="chainDepth"/> parents for <paramref name="duration"/> seconds. A rig already fully ragdolled is left as
    /// it is. Returns the number of dynamic bodies the chain uses.
    /// </summary>
    /// <summary>The simulated (dynamic) body of a bone, if it has one right now, and its world position.</summary>
    public bool TryGetDynamicBody(Entity rig, string bone, out BodyHandle handle, out Vector3D<double> position)
    {
        handle = default; position = default;
        if (!_instances.TryGetValue(rig, out var instance) || !instance.SlotByBone.TryGetValue(bone, out int i)) return false;
        var slot = instance.Slots[i];
        if (!slot.Exists || slot.Body.Kinematic) return false;
        handle = slot.Body.Handle;
        position = _bepu.GetPose(handle).Position;
        return true;
    }

    /// <summary>A simulated body's linear velocity (m/s, world). False when the bone has no dynamic body.</summary>
    public bool TryGetBodyVelocity(Entity rig, string bone, out Vector3 linear)
    {
        linear = default;
        if (!TryGetDynamicBody(rig, bone, out var handle, out _)) return false;
        linear = _bepu.GetVelocity(handle).Linear;
        return true;
    }

    /// <summary>Adds to a simulated body's velocity (m/s, rad/s, world). False when the bone has no dynamic body.</summary>
    public bool AddBodyVelocity(Entity rig, string bone, Vector3 linear, Vector3 angular)
    {
        if (!TryGetDynamicBody(rig, bone, out var handle, out _)) return false;
        _bepu.AddVelocity(handle, linear, angular);
        return true;
    }

    public int EnterPartial(Entity rig, string bone, int chainDepth, float duration)
    {
        if (!TryGetRagdoll(rig, out _)) return 0;
        ref var ragdoll = ref rig.Get<RagdollComponent>();
        if (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp) return 0;

        var instance = _instances.TryGetValue(rig, out var existing) ? existing : CreateInstance(rig, ragdoll);
        if (instance == null) return 0;

        var chain = ResolveChain(instance, bone, chainDepth);
        if (chain.Count == 0) return 0;

        if (ragdoll.Mode != RagdollMode.Partial) instance.PartialSet.Clear();
        foreach (int slot in chain) instance.PartialSet.Add(slot);

        ragdoll.Mode = RagdollMode.Partial;
        ragdoll.PartialTimeLeft = MathF.Max(ragdoll.PartialTimeLeft, duration);
        ragdoll.ModeTime = 0f;
        return instance.PartialSet.Count;
    }

    /// <summary>
    /// Ends any ragdoll: the current (simulated) pose is captured as a recovery snapshot that AnimationFightSystem blends
    /// away over <paramref name="recoverySeconds"/>, so the rig eases back into its animation instead of popping.
    /// </summary>
    public void ExitRagdoll(Entity rig, float recoverySeconds = 0.4f)
    {
        if (!TryGetRagdoll(rig, out var current) || current.Mode == RagdollMode.Animated) return;

        // Structural changes first (they move the entity to another archetype); component refs are taken afterwards.
        if (recoverySeconds > 0f && SkeletonHierarchy.IsAlive(rig))
        {
            var snapshot = _evaluation.CaptureCurrentSnapshot(rig, "ragdoll-recovery", recoverySeconds);
            if (!rig.Has<AnimationFightComponent>()) AddComponent(rig, new AnimationFightComponent());
            ref var fight = ref rig.Get<AnimationFightComponent>();
            fight.TemporaryRecoveryPose = snapshot;
            fight.Weight = 1f;
            fight.OvershootPeak = 0f;
            fight.DecayRate = 1f / recoverySeconds;
        }

        // Rigs without any animation layer are not re-posed by AnimationEvaluationSystem; mark them so the rest pose is
        // restored next frame instead of leaving the bones where the ragdoll dropped them.
        if (!rig.Has<AnimatedRigComponent>()) AddComponent(rig, new AnimatedRigComponent());

        ref var ragdoll = ref rig.Get<RagdollComponent>();
        ragdoll.Mode = RagdollMode.Animated;
        ragdoll.PhysicsWeight = 0f;
        ragdoll.ModeTime = 0f;
        if (_instances.TryGetValue(rig, out var instance)) DestroyInstance(instance);
    }

    /// <summary>
    /// Applies an impulse to the simulated body of <paramref name="bone"/> (or its nearest ancestor with one). Returns false
    /// when that part is not simulated right now (the caller then falls back to a procedural flinch).
    /// </summary>
    public bool ApplyImpulse(Entity rig, string bone, Vector3 impulse, Vector3D<double> worldPoint)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        int slot = FindSlot(instance, bone);
        if (slot < 0) return false;

        if (instance.Verlet is { } verlet)
        {
            verlet.ApplyImpulse(slot, impulse);
            return true;
        }

        var s = instance.Slots[slot];
        if (!s.Exists || s.Body.Kinematic)
            return false;

        _bepu.ApplyImpulse(s.Body.Handle, impulse, worldPoint);
        return true;
    }

    /// <summary>A body that lies or falls goes through a wormhole as it is.</summary>
    [Event]
    public void OnCrossed(Entity<RagdollComponent> rig, ref SpaceCrossedEvent ev)
    {
        if (!_instances.TryGetValue(rig.Owner, out var instance)) return;
        instance.ReboundTimeLeft = 0f; // that surface is on the other side
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists) continue;
            var pose = _bepu.GetPose(slot.Body.Handle);
            var velocity = _bepu.GetVelocity(slot.Body.Handle);
            var offset = (pose.Position - ev.From).ToFloat();
            _bepu.Teleport(slot.Body.Handle, new WorldPose(ev.To + Vector3.Transform(offset, ev.Turn).ToDouble(), Quaternion.Normalize(ev.Turn * pose.Orientation)));
            _bepu.SetVelocity(slot.Body.Handle, new BodyVelocity(ev.Linear(velocity.Linear, offset), ev.Angular(velocity.Angular)));
            slot.HasPrev = false; // not something that hit it
        }
    }

    /// <summary>World pose of the simulated root body (pelvis), e.g. to stand the character up where it fell.</summary>
    public bool TryGetRootBodyPose(Entity rig, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_instances.TryGetValue(rig, out var instance) || instance.RootSlot < 0) return false;
        if (instance.Verlet is { } verlet)
            return verlet.TryGetBonePose(instance.RootSlot, out position, out rotation);
        var s = instance.Slots[instance.RootSlot];
        if (!s.Exists) return false;
        var pose = _bepu.GetPose(s.Body.Handle);
        position = pose.Position;
        rotation = pose.Orientation;
        return true;
    }

    /// <summary>Speed of the fastest simulated body (m/s): ragdolls come to rest when this stays low.</summary>
    public float MaxBodySpeed(Entity rig)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return 0f;
        float max = 0f;
        foreach (var s in instance.Slots)
            if (s.Exists && !s.Body.Kinematic)
                max = MathF.Max(max, _bepu.GetVelocity(s.Body.Handle).Linear.Length());
        return max;
    }

    /// <summary>The collider slot a bone maps to: its own collider or the nearest ancestor's.</summary>
    public int FindSlot(RagdollInstance instance, string bone)
    {
        if (instance.SlotByBone.TryGetValue(bone, out int direct)) return direct;
        if (!instance.Bones.TryGetValue(bone, out var entity)) return -1;
        for (int depth = 0; depth < SkeletonHierarchy.MaxDepth && SkeletonHierarchy.TryGetParent(entity, out var parent); depth++)
        {
            if (parent.Has<BoneComponent>() && instance.SlotByBone.TryGetValue(parent.Get<BoneComponent>().BoneName ?? string.Empty, out int slot))
                return slot;
            entity = parent;
        }
        return -1;
    }

    /// <summary>
    /// The hit slot plus up to <paramref name="depth"/> ancestors, never including the root body (it stays the kinematic
    /// anchor). A hit on the root itself shakes the spine chain above it instead.
    /// </summary>
    public List<int> ResolveChain(RagdollInstance instance, string bone, int depth)
    {
        var chain = new List<int>(4);
        int slot = FindSlot(instance, bone);
        if (slot < 0) return chain;

        if (slot == instance.RootSlot)
        {
            slot = -1;
            for (int i = 0; i < instance.Slots.Count; i++)
            {
                if (instance.Slots[i].Parent != instance.RootSlot) continue;
                if (slot < 0 || instance.Slots[i].Def.Zone is HitZone.Abdomen or HitZone.Chest) slot = i;
                if (instance.Slots[i].Def.Zone is HitZone.Abdomen or HitZone.Chest) break;
            }
            if (slot < 0) return chain;
        }

        chain.Add(slot);
        int parent = instance.Slots[slot].Parent;
        while (depth-- > 0 && parent >= 0 && parent != instance.RootSlot)
        {
            chain.Add(parent);
            parent = instance.Slots[parent].Parent;
        }
        return chain;
    }

    // =========================================================================================================
    // Instance lifetime
    // =========================================================================================================

    private bool TryGetRagdoll(Entity rig, out RagdollComponent ragdoll)
    {
        ragdoll = default;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) return false;
        ragdoll = rig.Get<RagdollComponent>();
        return true;
    }

    private static void SetMode(ref RagdollComponent ragdoll, RagdollMode mode)
    {
        if (ragdoll.Mode == mode) return;
        ragdoll.Mode = mode;
        ragdoll.ModeTime = 0f;
    }

    private RagdollInstance? CreateInstance(Entity rig, in RagdollComponent ragdoll, bool register = true)
    {
        if (!ragdoll.Profile.IsValid) return null;
        var profile = Proto.TryIndex<RagdollProfilePrototype>(ragdoll.Profile.Id!);
        if (profile == null || profile.Bodies.Count == 0)
        {
            if (_warned.Add(ragdoll.Profile.Id!)) LogWarning($"Ragdoll profile '{ragdoll.Profile.Id}' is missing or has no bodies.");
            return null;
        }

        var instance = new RagdollInstance { Rig = rig, Profile = profile, Group = _bepu.AllocateCollisionGroup() };
        SkeletonHierarchy.BuildBoneNameMap(rig, instance.Bones);

        float fractionSum = 0f;
        foreach (var def in profile.Bodies) fractionSum += MathF.Max(0f, def.MassFraction);
        if (fractionSum <= 0f) fractionSum = 1f;

        foreach (var def in RagdollAuthoring.OrderParentsFirst(profile, instance.Bones))
        {
            if (!instance.Bones.TryGetValue(def.Bone, out var bone)) continue;
            instance.SlotByBone[def.Bone] = instance.Slots.Count;
            instance.SlotByEntity[bone] = instance.Slots.Count;
            instance.Slots.Add(new BodySlot
            {
                Def = def,
                Bone = bone,
                // Keep a 0.8 kg inertia floor on small distal limbs (hands/neck) so the chest:hand mass ratio
                // stays well-conditioned for the iterative constraint solver.
                Mass = MathF.Max(0.8f, profile.TotalMass * MathF.Max(0f, def.MassFraction) / fractionSum),
                Limb = LimbConditionComponent.LimbOf(def.Bone),
                ActiveJoint = ActiveJointOf(def.Bone)
            });
        }

        if (instance.Slots.Count == 0)
        {
            if (_warned.Add(profile.ID + "#bones")) LogWarning($"Ragdoll profile '{profile.ID}' matches no bone of entity #{rig.Id}.");
            return null;
        }

        foreach (var slot in instance.Slots)
        {
            string? parent = RagdollAuthoring.FindParentBody(profile, slot.Def.Bone, instance.Bones);
            slot.Parent = parent != null && instance.SlotByBone.TryGetValue(parent, out int p) ? p : -1;
        }

        instance.RootSlot = instance.Slots.FindIndex(s => s.Parent < 0);
        instance.IgnoreMasks = SelfCollisionMasks(instance);
        if (register) _instances[rig] = instance;
        return instance;
    }

    /// <summary>
    /// A ragdoll's own bodies collide (an arm cannot pass through the chest, a leg through the other leg), except the pairs
    /// that sit against each other by construction and that the joints already keep apart: parent and child, bodies hung
    /// off the same parent (the thighs on the hips, the arms and neck on the chest), and a body with its grandparent when the
    /// one between is a trunk body (a box, or two or more children) or a short link (the neck): the upper arm against the spine, the
    /// head against the chest.
    /// </summary>
    public bool SelfCollision { get; set; } = true;
    /// <summary>A link shorter than this (m) counts as part of the joint around it (see <see cref="SelfCollisionMasks"/>).</summary>
    public const float ShortLink = 0.1f;

    // =========================================================================================================
    // Proxies: a standing character near a ragdoll gets copies of its colliders, so the ragdoll lands on it, leans on it
    // or is pushed by it instead of passing through (the standing body has no physics bodies of its own). The copies are
    // dynamic bodies with each part's real mass, set moving along the animation every frame (DynamicProxies): they push
    // a ragdoll as hard as a body part of that mass would, and give way to it, instead of the infinite mass of a
    // kinematic body. They never touch the world or each other (BodyCollisionGroups).
    // =========================================================================================================

    /// <summary>Animated characters this close (m) to a full ragdoll get kinematic collider proxies.</summary>
    public float ProxyRange { get; set; } = 2.5f;
    public int MaxProxyRigs { get; set; } = 2;
    public bool Proxies { get; set; } = true;
    /// <summary>Proxies as finite-mass dynamic bodies driven along the animation (on), or kinematic (infinite mass).</summary>
    public bool DynamicProxies { get; set; } = true;

    private readonly Dictionary<Entity, RagdollInstance> _proxies = new();
    private readonly List<Vector3D<double>> _ragdollRoots = new();
    private readonly HashSet<Entity> _proxyScratch = new();
    private readonly List<Entity> _proxyDrop = new();

    /// <summary>Rigs that have collider proxies right now (tests, debug).</summary>
    public int ProxyCount => _proxies.Count;
    public bool HasProxy(Entity rig) => _proxies.ContainsKey(rig);

    private void UpdateProxies(float dt)
    {
        _ragdollRoots.Clear();
        if (Proxies)
            foreach (var (rig, instance) in _instances)
            {
                if (instance.RootSlot < 0) continue;
                var rootSlot = instance.Slots[instance.RootSlot];
                if (!rootSlot.Exists || rootSlot.Body.Kinematic || !_bepu.IsAwake(rootSlot.Body.Handle)) continue;
                _ragdollRoots.Add(_bepu.GetPose(rootSlot.Body.Handle).Position);
            }

        // Who needs one: alive, animated (no ragdoll instance of its own), near some AWAKE full ragdoll (capped to MaxProxyRigs).
        _proxyScratch.Clear();
        if (_ragdollRoots.Count > 0 && MaxProxyRigs > 0)
        {
            float range2 = ProxyRange * ProxyRange;
            Core.World.Query(in _query, (Entity rig, ref RagdollComponent ragdoll, ref TransformComponent transform) =>
            {
                if (_proxyScratch.Count >= MaxProxyRigs) return;
                if (_instances.ContainsKey(rig) || ragdoll.Mode != RagdollMode.Animated || rig.Has<DeadComponent>()) return;
                var at = transform.Position;
                foreach (var r in _ragdollRoots)
                    if (Vector3D.DistanceSquared(r, at) < range2) { _proxyScratch.Add(rig); return; }
            });
        }

        // Drop the ones no longer needed (zero per-frame heap allocation).
        _proxyDrop.Clear();
        foreach (var rig in _proxies.Keys)
            if (!_proxyScratch.Contains(rig) || !SkeletonHierarchy.IsAlive(rig))
                _proxyDrop.Add(rig);
        for (int i = 0; i < _proxyDrop.Count; i++)
        {
            var rig = _proxyDrop[i];
            DestroyBodies(_proxies[rig]);
            _proxies.Remove(rig);
        }

        foreach (var rig in _proxyScratch)
        {
            if (!_proxies.TryGetValue(rig, out var proxy))
            {
                var ragdoll = rig.Get<RagdollComponent>();
                proxy = CreateInstance(rig, ragdoll, register: false);
                if (proxy == null) continue;
                _proxies[rig] = proxy;
            }
            ReadAnimatedPoses(proxy);
            for (int i = 0; i < proxy.Slots.Count; i++)
            {
                var slot = proxy.Slots[i];
                var pose = new WorldPose(slot.Animated.Center, slot.Animated.Rotation);
                if (!slot.Exists)
                {
                    // Dynamic, with the limb's own mass, and driven along the animation every frame: a kinematic copy has
                    // infinite mass, so a fist or foot moving through a ragdoll flung it at the limb's full speed.
                    slot.Body = _bepu.AddColliderBody(slot.Def, pose, slot.Mass, kinematic: !DynamicProxies, proxy.Group, collisionMember: -1, proxy: true);
                    slot.Exists = true;
                }
                else _bepu.DriveKinematic(slot.Body.Handle, pose, _bepu.PeekStepTime(dt));
            }
            proxy.BuiltMode = RagdollMode.Active;
        }
    }

    private static ulong[] SelfCollisionMasks(RagdollInstance instance)
    {
        int n = instance.Slots.Count;
        var masks = new ulong[n];
        var children = new int[n];
        foreach (var s in instance.Slots) if (s.Parent >= 0) children[s.Parent]++;
        void Ignore(int a, int b)
        {
            if (a < 0 || b < 0 || a == b || a >= 64 || b >= 64) return;
            masks[a] |= 1UL << b; masks[b] |= 1UL << a;
        }
        for (int i = 0; i < n; i++)
        {
            int p = instance.Slots[i].Parent;
            if (p < 0) continue;
            Ignore(i, p);
            for (int j = 0; j < n; j++) if (j != i && instance.Slots[j].Parent == p) Ignore(i, j);
            int g = instance.Slots[p].Parent;
            if (g < 0) continue;
            var mid = instance.Slots[p].Def;
            bool shortLink = mid.Shape is ColliderShapeKind.Capsule or ColliderShapeKind.Cylinder && BoneColliderMath.ScaledLength(mid) < ShortLink;
            if (children[p] >= 2 || shortLink || mid.Shape == ColliderShapeKind.Box)
            {
                Ignore(i, g);
                // ...and whatever else hangs off the grandparent (the upper arm against the neck's neighbours, etc.).
                for (int j = 0; j < n; j++) if (j != p && instance.Slots[j].Parent == g) Ignore(i, j);
            }
        }
        return masks;
    }

    private void DestroyInstance(RagdollInstance instance)
    {
        DestroyBodies(instance);
        _instances.Remove(instance.Rig);
    }

    private void DestroyBodies(RagdollInstance instance)
    {
        instance.Verlet = null;
        if (instance.Balance is { } balance) _bepu.RemoveConstraint(balance);
        instance.Balance = null;

        foreach (var slot in instance.Slots)
            if (slot.Joint != null) { _bepu.RemoveRagdollJoint(slot.Joint); slot.Joint = null; }

        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists) continue;
            _bepu.RemoveColliderBody(ref slot.Body);
            slot.Exists = false;
        }

        instance.BuiltMode = RagdollMode.Animated;
    }

    private void PurgeDead()
    {
        if (_instances.Count == 0) return;
        _dead.Clear();
        foreach (var (rig, _) in _instances)
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) _dead.Add(rig);
        foreach (var rig in _dead) DestroyInstance(_instances[rig]);
    }

    // =========================================================================================================
    // Joint limits from the skeleton
    // =========================================================================================================

    /// <summary>Degrees of slack past (or, negative, inside) the IK limits. The limit springs are soft (30 Hz at the 60 Hz step) and the body's weight presses a folded knee a few degrees past its stop, so the stop sits 3 degrees inside the IK limit.</summary>
    public float JointLimitSlack { get; set; } = -3f;

    private readonly Dictionary<string, BoneJointDefinition> _jointScratch = new(StringComparer.Ordinal);
    private Quaternion[] _restRotations = Array.Empty<Quaternion>();

    /// <summary>
    /// The joint for <paramref name="slot"/> with limits measured from the skeleton's rest pose: the child body's rest
    /// orientation in its parent body's frame (<paramref name="restRelative"/>), and, where the rig has an
    /// <see cref="IKJointConstraintComponent"/> for the bone, the IK limits (hinge range from straight, cone angle) turned
    /// into ranges about that rest. Before this, the limits were measured from whatever pose the ragdoll started in, so
    /// a knee that went limp half bent could fold back past straight or bend through the thigh.
    /// </summary>
    private BoneJointDefinition RestJoint(RagdollInstance instance, BodySlot slot, BodySlot parent, out Quaternion? restRelative)
    {
        restRelative = null;
        var def = slot.Def.Joint;
        var skeleton = _evaluation.GetBakedPoses(instance.Rig)?.Skeleton;
        if (skeleton == null || skeleton.Count == 0 ||
            !skeleton.TryFind(slot.Def.Bone, out int ci) || !skeleton.TryFind(parent.Def.Bone, out int pi)) return def;

        if (_restRotations.Length < skeleton.Count) _restRotations = new Quaternion[skeleton.Count];
        var rots = _restRotations.AsSpan(0, skeleton.Count);
        skeleton.ForwardRotations(skeleton.Rest, rots);
        Quaternion childBone = rots[ci], parentBone = rots[pi];
        Quaternion childBody = Quaternion.Concatenate(ShapeRotation(slot.Def), childBone);
        Quaternion parentBody = Quaternion.Concatenate(ShapeRotation(parent.Def), parentBone);
        restRelative = Quaternion.Normalize(Quaternion.Concatenate(childBody, Quaternion.Inverse(parentBody)));

        if (!skeleton.Constraints.TryGetValue(slot.Def.Bone, out var ik) || ik.Type == IKConstraintType.None) return def;
        var joint = CopyJoint(slot.Def.Bone, def);
        float slack = JointLimitSlack;
        if (ik.Type == IKConstraintType.Hinge && def.Kind == RagdollJointKind.Hinge)
        {
            // IK hinge angles are measured from straight (child along the parent bone), positive = flexion about the
            // bone's axis. The joint measures from rest, so subtract the rest bend; flip if the two axes disagree.
            Vector3 hingeLocal = def.HingeAxis.LengthSquared() > 1e-8f ? Vector3.Normalize(def.HingeAxis) : Vector3.UnitX;
            Vector3 ikAxis = ik.HingeAxis.LengthSquared() > 1e-8f ? Vector3.Normalize(ik.HingeAxis) : Vector3.UnitX;
            float sign = Vector3.Dot(hingeLocal, ikAxis) < 0f ? -1f : 1f;
            Vector3 axis = Vector3.Transform(hingeLocal, childBone);
            int bendParent = skeleton.Parents[ci] >= 0 ? skeleton.Parents[ci] : pi;
            float rest = SignedAngle(Vector3.Transform(Vector3.UnitY, rots[bendParent]), Vector3.Transform(Vector3.UnitY, childBone), axis) * 180f / MathF.PI;
            float lo = sign > 0 ? ik.MinAngleDegrees : -ik.MaxHingeAngleDegrees;
            float hi = sign > 0 ? ik.MaxHingeAngleDegrees : -ik.MinAngleDegrees;
            joint.HingeMinDegrees = lo - rest - slack;
            joint.HingeMaxDegrees = hi - rest + slack;
        }
        else if (ik.Type == IKConstraintType.Cone && def.Kind == RagdollJointKind.Ball && ik.MaxAngleDegrees > 0f)
        {
            joint.SwingLimitDegrees = Math.Clamp(MathF.Min(def.SwingLimitDegrees, ik.MaxAngleDegrees + slack), 1f, 179f);
        }
        else if (Asswipe.Shared.Extensions.FabrikJointLimit.IsAnatomical(ik.Type) && def.Kind == RagdollJointKind.Ball)
        {
            // Anatomical joints are already measured from rest: the widest swing becomes the cone, the twist range carries over.
            float swing = MathF.Max(MathF.Max(ik.SwingXMaxDegrees, -ik.SwingXMinDegrees), MathF.Max(ik.SwingZMaxDegrees, -ik.SwingZMinDegrees));
            joint.SwingLimitDegrees = Math.Clamp(MathF.Min(def.SwingLimitDegrees, swing + slack), 1f, 179f);
            joint.TwistMinDegrees = MathF.Max(def.TwistMinDegrees, ik.TwistMinDegrees - slack);
            joint.TwistMaxDegrees = MathF.Min(def.TwistMaxDegrees, ik.TwistMaxDegrees + slack);
            if (joint.TwistMinDegrees > joint.TwistMaxDegrees) (joint.TwistMinDegrees, joint.TwistMaxDegrees) = (def.TwistMinDegrees, def.TwistMaxDegrees);
        }
        return joint;
    }

    private BoneJointDefinition CopyJoint(string bone, BoneJointDefinition src)
    {
        if (!_jointScratch.TryGetValue(bone, out var j)) _jointScratch[bone] = j = new BoneJointDefinition();
        j.Kind = src.Kind; j.SwingLimitDegrees = src.SwingLimitDegrees; j.TwistMinDegrees = src.TwistMinDegrees;
        j.TwistMaxDegrees = src.TwistMaxDegrees; j.HingeAxis = src.HingeAxis; j.HingeMinDegrees = src.HingeMinDegrees;
        j.HingeMaxDegrees = src.HingeMaxDegrees; j.Strength = src.Strength;
        return j;
    }

    private static Quaternion ShapeRotation(BoneColliderDefinition def) =>
        def.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(def.Rotation) : Quaternion.Identity;

    private static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        from -= axis * Vector3.Dot(from, axis); to -= axis * Vector3.Dot(to, axis);
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return 0f;
        from = Vector3.Normalize(from); to = Vector3.Normalize(to);
        return MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));
    }

    // =========================================================================================================
    // Per frame
    // =========================================================================================================

    // =========================================================================================================
    // Soft limits and tissue tension ("Improving ragdolls": soft limits plus a pull toward the neutral body posture)
    // =========================================================================================================

    /// <summary>Tension torque per kg of body (N·m/kg): enough to drift limbs toward the relaxed pose, too little to lift them against gravity.</summary>
    public float TensionPerKg { get; set; } = 1.2f;
    /// <summary>Tension spring frequency (Hz), critically damped: it also gives the joints some weight.</summary>
    public float TensionFrequency { get; set; } = 3f;
    /// <summary>Tension on a dead body, as a share of a living one's.</summary>
    public float DeadTensionScale { get; set; } = 1f;
    /// <summary>Relaxed bend of a hinge (knee, elbow) as a share of its range from straight, when the profile has no neutral pose key.</summary>
    public float NeutralHingeShare { get; set; } = 0.3f;

    /// <summary>Soft joint limits on (the hard stops stay behind them).</summary>
    public bool SoftLimits { get; set; } = true;
    /// <summary>The soft zone: this share of a joint's range before each stop (clamped to <see cref="SoftLimitMinDegrees"/>..<see cref="SoftLimitMaxDegrees"/>).</summary>
    public float SoftLimitShare { get; set; } = 0.3f;
    public float SoftLimitMinDegrees { get; set; } = 8f;
    public float SoftLimitMaxDegrees { get; set; } = 30f;
    /// <summary>How hard the joint is slowed in the soft zone while moving toward the stop (viscous brake, 1/s at the stop: ramps in through the zone).</summary>
    public float SoftLimitDamping { get; set; } = 30f;
    /// <summary>The gentle spring back out of the soft zone (rad/s² at the stop).</summary>
    public float SoftLimitStiffness { get; set; } = 25f;

    /// <summary>Last measured joint angle per slot (tests): hinge angle, or swing, from rest (radians).</summary>
    public readonly Dictionary<(Entity, string), float> JointAngles = new();
    /// <summary>Last measured hinge rate per slot (tests, rad/s).</summary>
    public readonly Dictionary<(Entity, string), float> JointRates = new();

    /// <summary>The relaxed orientation of <paramref name="slot"/>'s body in its parent body's frame.</summary>
    private Quaternion NeutralFor(RagdollInstance instance, BodySlot slot, BodySlot parent, RagdollJointHandles joint)
    {
        var baked = _evaluation.GetBakedPoses(instance.Rig);
        var skeleton = baked?.Skeleton;
        if (baked != null && skeleton != null && !string.IsNullOrEmpty(instance.Profile.NeutralPose) &&
            skeleton.TryFind(slot.Def.Bone, out int ci) && skeleton.TryFind(parent.Def.Bone, out int pi) &&
            baked.TryGet(instance.Profile.NeutralPose, out var pose) && pose.Bones.Length == skeleton.Count)
        {
            if (_restRotations.Length < skeleton.Count) _restRotations = new Quaternion[skeleton.Count];
            var rots = _restRotations.AsSpan(0, skeleton.Count);
            skeleton.ForwardRotations(pose.Bones, rots);
            Quaternion childBody = Quaternion.Concatenate(ShapeRotation(slot.Def), rots[ci]);
            Quaternion parentBody = Quaternion.Concatenate(ShapeRotation(parent.Def), rots[pi]);
            return Quaternion.Normalize(Quaternion.Concatenate(childBody, Quaternion.Inverse(parentBody)));
        }
        if (joint.Kind == RagdollJointKind.Hinge)
        {
            // Part bent from straight: the share of the range past the straightest the stop allows (0 when rest is inside).
            float lo = joint.HingeMin, hi = joint.HingeMax;
            float bend = lo + (hi - lo) * Math.Clamp(NeutralHingeShare, 0f, 1f);
            var d = Quaternion.CreateFromAxisAngle(joint.HingeAxisLocal, bend);
            return Quaternion.Normalize(Quaternion.Concatenate(d, joint.RestRelative));
        }
        return joint.RestRelative;
    }

    private void ApplySoftLimits(BodySlot slot, BodySlot parent, float dt)
    {
        var j = slot.Joint!;
        if (j.Kind is not (RagdollJointKind.Ball or RagdollJointKind.Hinge) || dt <= 0f) return;
        var a = _bepu.GetLocalPose(parent.Body.Handle);
        var b = _bepu.GetLocalPose(slot.Body.Handle);
        Vector3 wr = _bepu.GetVelocity(slot.Body.Handle).Angular - _bepu.GetVelocity(parent.Body.Handle).Angular;
        Quaternion rel = Quaternion.Normalize(Quaternion.Concatenate(b.Orientation, Quaternion.Inverse(a.Orientation)));
        Quaternion d = Quaternion.Normalize(Quaternion.Concatenate(rel, Quaternion.Inverse(j.RestRelative))); // rest^-1 * rel, child frame
        if (d.W < 0f) d = -d;
        BodyHandle? ph = parent.Body.Kinematic ? null : parent.Body.Handle;
        _zone = 0f;
        _zoneAxis = Vector3.Zero;
        MeasureAndPush(slot, j, a, b, rel, d, wr, ph, dt);
        Vector3 axisLocal = _zoneAxis.LengthSquared() > 0.5f ? Vector3.Transform(_zoneAxis, Quaternion.Inverse(a.Orientation)) : Vector3.Zero;
        _bepu.SetJointBrake(j, axisLocal, SoftLimits ? _zone * SoftLimitDamping : 0f);
    }

    /// <summary>How deep into a soft zone (0..1) the joint being measured is, moving toward the stop.</summary>
    private float _zone;
    /// <summary>World axis of the deepest soft zone (the way toward that stop).</summary>
    private Vector3 _zoneAxis;

    private void MeasureAndPush(BodySlot slot, RagdollJointHandles j, RigidPose a, RigidPose b, Quaternion rel, Quaternion d, Vector3 wr, BodyHandle? ph, float dt)
    {
        if (j.Kind == RagdollJointKind.Hinge)
        {
            float angle = 2f * MathF.Atan2(Vector3.Dot(new Vector3(d.X, d.Y, d.Z), j.HingeAxisLocal), d.W);
            JointAngles[(slot.Bone, slot.Def.Bone)] = angle;
            Vector3 axis = Vector3.Normalize(Vector3.Transform(j.HingeAxisLocal, b.Orientation));
            JointRates[(slot.Bone, slot.Def.Bone)] = Vector3.Dot(wr, axis);
            SoftRange(ph, slot, axis, angle, j.HingeMin, j.HingeMax, Vector3.Dot(wr, axis), dt);
            return;
        }

        // Swing: the long axis' angle from where it rests in the parent.
        Vector3 cur = Vector3.Transform(Vector3.UnitY, rel), rest = Vector3.Transform(Vector3.UnitY, j.RestRelative);
        float swing = MathF.Acos(Math.Clamp(Vector3.Dot(cur, rest), -1f, 1f));
        JointAngles[(slot.Bone, slot.Def.Bone)] = swing;
        Vector3 n = Vector3.Cross(rest, cur);
        if (n.LengthSquared() > 1e-8f)
        {
            Vector3 axis = Vector3.Normalize(Vector3.Transform(Vector3.Normalize(n), a.Orientation));
            SoftRange(ph, slot, axis, swing, float.NegativeInfinity, j.SwingMax, Vector3.Dot(wr, axis), dt);
        }
        // Twist about the long axis.
        if (j.TwistMax > j.TwistMin)
        {
            float twist = 2f * MathF.Atan2(d.Y, d.W);
            Vector3 axis = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, b.Orientation));
            SoftRange(ph, slot, axis, twist, j.TwistMin, j.TwistMax, Vector3.Dot(wr, axis), dt);
        }
    }

    /// <summary>
    /// Inside the soft zone before a stop the joint slows (damping that ramps in toward the stop, only while moving toward it)
    /// and is eased back out by a gentle spring: muscles, ligaments and tendons reaching their stretch.
    /// </summary>
    private void SoftRange(BodyHandle? parent, BodySlot slot, Vector3 axis, float angle, float lo, float hi, float rate, float dt)
    {
        float range = float.IsFinite(lo) ? hi - lo : 2f * hi;
        if (!SoftLimits || range <= 1e-3f) return;
        float margin = Math.Clamp(range * SoftLimitShare, SoftLimitMinDegrees * MathF.PI / 180f, SoftLimitMaxDegrees * MathF.PI / 180f);
        margin = MathF.Min(margin, range * 0.45f);
        // The brake (in the solver) slows it through the zone; this eases it back out.
        float delta = 0f;
        if (angle > hi - margin)
        {
            float p = MathF.Min(1.5f, (angle - (hi - margin)) / margin);
            if (rate > 0f && p > _zone) { _zone = MathF.Min(1f, p); _zoneAxis = axis; }
            delta -= p * p * SoftLimitStiffness * dt;
        }
        else if (float.IsFinite(lo) && angle < lo + margin)
        {
            float p = MathF.Min(1.5f, (lo + margin - angle) / margin);
            if (rate < 0f && p > _zone) { _zone = MathF.Min(1f, p); _zoneAxis = axis; }
            delta += p * p * SoftLimitStiffness * dt;
        }
        // Do not inject soft-limit impulses into nearly stationary limbs (prevents resting corpses from fighting Bepu sleep!).
        if (delta != 0f && MathF.Abs(rate) > 0.08f) _bepu.ChangeRelativeSpin(parent, slot.Body.Handle, axis, delta);
    }

    private static void ReadAnimatedPoses(RagdollInstance instance)
    {
        foreach (var slot in instance.Slots)
        {
            if (!SkeletonHierarchy.IsAlive(slot.Bone)) continue;
            var world = slot.Bone.Get<TransformComponent>().WorldMatrix;
            slot.AnimatedBoneRotation = BoneColliderMath.ExtractRotation(world);
            slot.Animated = BoneColliderMath.GetWorldPose(world.GetTranslation(), slot.AnimatedBoneRotation, slot.Def);
        }
    }

    /// <summary>Which slots must exist, and which of them are dynamic, for the requested mode.</summary>
    private void Reconcile(RagdollInstance instance, in RagdollComponent ragdoll)
    {
        bool full = ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp;
        instance.ReducedPassive = full && _evaluation.ReducePassiveJoints(instance.Rig, ragdoll, instance.ReducedPassive);

        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var slot = instance.Slots[i];
            bool held = full && ragdoll.HoldRoot && i == instance.RootSlot;
            bool dynamic = !held && (full || instance.PartialSet.Contains(i));
            bool anchor = held || !full && !dynamic && IsAnchor(instance, i);
            bool wanted = dynamic || anchor;

            if (wanted && !slot.Exists)
            {
                var pose = new WorldPose(slot.Animated.Center, slot.Animated.Rotation);
                slot.Body = _bepu.AddColliderBody(slot.Def, pose, slot.Mass, kinematic: !dynamic, instance.Group, speculativeMargin: FastContactMargin,
                    collisionMember: SelfCollision && i < 64 ? i : -1, collisionIgnore: SelfCollision ? instance.IgnoreMasks[i] : 0UL);
                slot.Exists = true;
                slot.HasPrev = false;
            }
            else if (!wanted && slot.Exists)
            {
                if (slot.Joint != null) { _bepu.RemoveRagdollJoint(slot.Joint); slot.Joint = null; }
                foreach (var other in instance.Slots)
                    if (other.Joint != null && other.Parent == i) { _bepu.RemoveRagdollJoint(other.Joint); other.Joint = null; }
                _bepu.RemoveColliderBody(ref slot.Body);
                slot.Exists = false;
            }
            else if (slot.Exists && slot.Body.Kinematic == dynamic)
            {
                _bepu.SetKinematic(ref slot.Body, !dynamic);
                slot.HasPrev = false;
            }
        }

        // Joints: between every existing body and its existing parent body when at least one of them is dynamic.
        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var slot = instance.Slots[i];
            bool needJoint = slot.Exists && slot.Parent >= 0 && instance.Slots[slot.Parent].Exists &&
                             slot.Def.Joint.Kind != RagdollJointKind.None &&
                             (!slot.Body.Kinematic || !instance.Slots[slot.Parent].Body.Kinematic);

            if (needJoint && slot.Joint == null)
            {
                var parent = instance.Slots[slot.Parent];
                // Compute the pivot directly from slot.Animated (the exact collider pose slot.Body was spawned at!)
                // instead of slot.Bone's WorldMatrix, which can be stale/skipped after Verlet promotion or teleports.
                BoneColliderMath.BoneFromColliderPose(slot.Animated, slot.Def, out var pivot, out var boneRot);
                var joint = RestJoint(instance, slot, parent, out var restRelative);
                slot.Joint = _bepu.AddRagdollJoint(parent.Body.Handle, slot.Body.Handle, pivot, boneRot, joint, restRelative);
                slot.NeutralRelative = NeutralFor(instance, slot, parent, slot.Joint);
            }
            if (needJoint && slot.Joint != null)
            {
                var parentHandle = instance.Slots[slot.Parent].Body.Handle;
                _bepu.EnableMuscle(slot.Joint, parentHandle, slot.Body.Handle, ragdoll.Mode != RagdollMode.Limp);
                _bepu.EnablePassive(slot.Joint, parentHandle, slot.Body.Handle, !instance.ReducedPassive);
            }
            else if (!needJoint && slot.Joint != null)
            {
                _bepu.RemoveRagdollJoint(slot.Joint);
                slot.Joint = null;
            }
        }

        // Balance servo on the root body (Active only).
        bool wantBalance = ragdoll.Mode == RagdollMode.Active && !ragdoll.HoldRoot && instance.RootSlot >= 0 && instance.Slots[instance.RootSlot].Exists;
        if (wantBalance && instance.Balance == null)
            instance.Balance = _bepu.AddBalanceServo(instance.Slots[instance.RootSlot].Body.Handle, instance.Slots[instance.RootSlot].Animated.Rotation, 0f);
        else if (!wantBalance && instance.Balance is { } b)
        {
            _bepu.RemoveConstraint(b);
            instance.Balance = null;
        }

        instance.BuiltMode = ragdoll.Mode;
    }

    /// <summary>
    /// Per-frame anti-stretching & anti-explosion guard: ensures no dynamic ragdoll body has separated
    /// wildly from its parent joint socket or acquired non-finite coordinates, snapping stray limbs back cleanly.
    /// </summary>
    private void EnforceJointCohesion(RagdollInstance instance)
    {
        const float maxJointStretch = 0.35f;
        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var slot = instance.Slots[i];
            if (!slot.Exists || slot.Body.Kinematic || slot.Parent < 0) continue;
            var parent = instance.Slots[slot.Parent];
            if (!parent.Exists) continue;

            var aPose = _bepu.GetPose(parent.Body.Handle);
            var bPose = _bepu.GetPose(slot.Body.Handle);

            bool bad = !double.IsFinite(bPose.Position.X) || !double.IsFinite(bPose.Position.Y) || !double.IsFinite(bPose.Position.Z)
                    || !float.IsFinite(bPose.Orientation.W) || bPose.Orientation.LengthSquared() < 1e-6f;
            float maxDist = maxJointStretch + BoneColliderMath.ScaledLength(parent.Def) + BoneColliderMath.ScaledLength(slot.Def)
                          + parent.Def.Offset.Length() + slot.Def.Offset.Length() + 0.35f;

            double distSq = bad ? double.PositiveInfinity : (bPose.Position - aPose.Position).LengthSquared;
            if (!bad && distSq <= (double)maxDist * maxDist) continue;

            // Snap runaway limb back onto its anatomical offset from parent and damp its velocity!
            Vector3 localOffset = Vector3.Transform(
                (slot.Animated.Center - parent.Animated.Center).ToFloat(),
                Quaternion.Inverse(parent.Animated.Rotation));
            if (!float.IsFinite(localOffset.X) || localOffset.LengthSquared() > 2.0f) localOffset = new Vector3(0f, 0.2f, 0f);
            Quaternion relOri = Quaternion.Normalize(Quaternion.Concatenate(slot.Animated.Rotation, Quaternion.Inverse(parent.Animated.Rotation)));
            var snappedPos = aPose.Position + Vector3.Transform(localOffset, aPose.Orientation).ToDouble();
            var snappedOri = Quaternion.Normalize(Quaternion.Concatenate(relOri, aPose.Orientation));

            _bepu.Teleport(slot.Body.Handle, new WorldPose(snappedPos, snappedOri));
            var parentVel = _bepu.GetVelocity(parent.Body.Handle);
            _bepu.SetVelocity(slot.Body.Handle, new BodyVelocity(parentVel.Linear * 0.5f, Vector3.Zero));
            slot.HasPrev = false;
        }
    }

    /// <summary>Kinematic anchors: parents of a partial chain's top body.</summary>
    private static bool IsAnchor(RagdollInstance instance, int index)
    {
        foreach (int s in instance.PartialSet)
        {
            int parent = instance.Slots[s].Parent;
            if (parent == index && !instance.PartialSet.Contains(parent)) return true;
        }
        return false;
    }

    private void DriveBodies(RagdollInstance instance, in RagdollComponent ragdoll, float dt, bool dead)
    {
        // Muscles only hold the animated pose while the character is alive and conscious.
        float muscle = ragdoll.Mode switch
        {
            RagdollMode.Limp => 0f,
            RagdollMode.Partial => dead ? 0f : RagdollComponent.ConsciousFactor(ragdoll.Consciousness),
            _ => ragdoll.EffectiveMuscle(dead)
        };
        float scale = MathF.Max(0f, ragdoll.StrengthScale);
        bool hasCondition = SkeletonHierarchy.IsAlive(instance.Rig) && instance.Rig.Has<LimbConditionComponent>();
        var condition = hasCondition ? instance.Rig.Get<LimbConditionComponent>() : default;
        // The balance's servo settings (ImpactComplianceSystem, FallAndRecoveryStateSystem): per-joint spring frequency, and
        // a force scale on every joint.
        bool active = ragdoll.Mode == RagdollMode.Active && SkeletonHierarchy.IsAlive(instance.Rig) && instance.Rig.Has<ActiveRagdollRigComponent>();
        var rig = active ? instance.Rig.Get<ActiveRagdollRigComponent>() : default;
        active &= rig.Bound && rig.Frequency != null;
        float forceScale = active ? Math.Clamp(rig.ForceScale, 0f, 1f) : 1f;

        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists) continue;

            if (slot.Body.Kinematic)
            {
                _bepu.DriveKinematic(slot.Body.Handle, new WorldPose(slot.Animated.Center, slot.Animated.Rotation), dt);
                continue;
            }

            if (slot.Joint == null || slot.Parent < 0) continue;
            var parent = instance.Slots[slot.Parent];
            Quaternion target = Quaternion.Concatenate(slot.Animated.Rotation, Quaternion.Inverse(parent.Animated.Rotation));
            if (instance.MotorBlend < 1f)
                target = Quaternion.Slerp(slot.MotorStart, target, instance.MotorBlend);
            float torque = TorquePerKg * slot.Mass * muscle * scale * MathF.Max(0f, slot.Def.Joint.Strength);
            // The body's state: a hurt limb's muscles are weaker, and pain takes muscle from all of them.
            if (hasCondition) torque *= (slot.Limb is { } limb ? condition.Function(limb) : 1f) * condition.MotorGain;
            if (slot.SlackTime > 0f)
            {
                // Thrown by a blow: the muscle lets the limb go and takes it back over LimbImpactSlack.
                float t = 1f - slot.SlackTime / MathF.Max(0.01f, LimbImpactSlack);
                torque *= t * t;
                slot.SlackTime = MathF.Max(0f, slot.SlackTime - dt);
            }
            float frequency = MotorFrequency, damping = 1f;
            if (active)
            {
                torque *= forceScale;
                if (slot.ActiveJoint >= 0)
                {
                    frequency = rig.Frequency[slot.ActiveJoint];
                    if (rig.Support != null) torque = MathF.Max(torque, rig.Support[slot.ActiveJoint] * muscle * scale * forceScale);
                }
                damping = rig.DampingRatio;
            }
            slot.LastMotorTarget = target;
            _bepu.SetJointMotor(slot.Joint, target, torque, frequency, damping);
            if (instance.ReducedPassive) continue;
            // Tissue: a faint pull toward the relaxed pose (muscles at rest), on even when limp or dead, and the soft
            // limits that slow the joint as it nears the end of its range instead of letting it slam into the stop.
            float tension = TensionPerKg * slot.Mass * (dead ? DeadTensionScale : 1f);
            _bepu.SetJointTension(slot.Joint, slot.NeutralRelative, tension, TensionFrequency);
            ApplySoftLimits(slot, parent, dt);
        }

        if (instance.Balance is { } balance && instance.RootSlot >= 0)
        {
            var root = instance.Slots[instance.RootSlot];
            float torque = instance.Profile.TotalMass * 25f * Math.Clamp(ragdoll.Balance, 0f, 1f) * muscle * scale;
            if (active) torque *= forceScale * Math.Clamp(rig.UprightScale, 0f, 1f);
            _bepu.SetBalanceServo(balance, root.Animated.Rotation, torque, active ? rig.Frequency[(int)ActiveRagdollJoint.Pelvis] : 6f);
        }

        if (ragdoll.Mode == RagdollMode.Active) MatchRootPose(instance, ragdoll, dt, muscle * scale);
    }

    /// <summary>
    /// World-space pose matching: capped spring-dampers pull every body (the root hardest) onto its animated pose, so a conscious active
    /// ragdoll stands and moves with its animation while hits, contacts and gravity still push it around. The cap (a share
    /// of body weight) is what lets a strong enough blow, or losing consciousness, knock it over.
    /// </summary>
    private void MatchRootPose(RagdollInstance instance, in RagdollComponent ragdoll, float dt, float strength)
    {
        float match = Math.Clamp(ragdoll.PoseMatch, 0f, 1f) * strength;
        if (match <= 0f || dt <= 0f || instance.RootSlot < 0) return;
        var root = instance.Slots[instance.RootSlot];
        if (!root.Exists || root.Body.Kinematic) return;
        var rootPose = _bepu.GetPose(root.Body.Handle);
        if ((root.Animated.Center - rootPose.Position).LengthSquared > 4.0) return; // thrown or fallen: motors only

        Vector3 gravity = _bepu.GravityAt(rootPose.Position);
        float g = gravity.Length();
        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var slot = instance.Slots[i];
            if (!slot.Exists || slot.Body.Kinematic) continue;
            bool isRoot = i == instance.RootSlot;

            // The root carries the stance; every other body gets a softer pull and holds up its own weight, which is
            // what keeps the spine and arms from sagging under gravity while the joint motors shape the pose.
            float frequency = isRoot ? 3f : 2f;
            float k = (2f * MathF.PI * frequency) * (2f * MathF.PI * frequency);
            float c = 2f * 2f * MathF.PI * frequency;
            var pose = _bepu.GetPose(slot.Body.Handle);
            var velocity = _bepu.GetVelocity(slot.Body.Handle);
            Vector3 error = (slot.Animated.Center - pose.Position).ToFloat();
            Vector3 accel = error * k - velocity.Linear * c - gravity;

            float maxAccel = (isRoot ? 2.5f : 1.5f) * g * match + 0.01f;
            float len = accel.Length();
            if (len > maxAccel) accel *= maxAccel / len;
            _bepu.ApplyImpulse(slot.Body.Handle, accel * slot.Mass * dt, pose.Position);
        }
    }

    /// <summary>
    /// A body that lost a lot of speed in one frame while touching something hit a surface: queues a
    /// <see cref="RagdollImpactEvent"/> with damage from the rig's impact settings. Every other body that touched something,
    /// however softly, queues a <see cref="BodyContactEvent"/>.
    /// </summary>
    private void DetectImpacts(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        float threshold = MathF.Max(0.5f, ragdoll.ImpactThreshold);
        // One event per rig per frame: the hardest-hit body, plus a share of the others (a flat landing spreads the blow).
        RagdollImpactEvent? hardest = null;
        float others = 0f;
        float touch = MathF.Min(ContactMinSpeed, threshold);
        _rigContacts.Clear();
        foreach (var slot in instance.Slots)
        {
            slot.ImpactCooldown = MathF.Max(0f, slot.ImpactCooldown - dt);
            slot.ContactCooldown = MathF.Max(0f, slot.ContactCooldown - dt);
            if (!slot.Exists || slot.Body.Kinematic) { slot.HasPrev = false; continue; }

            Vector3 now = _bepu.GetVelocity(slot.Body.Handle).Linear;
            Vector3 prev = slot.PrevVelocity;
            bool had = slot.HasPrev;
            slot.PrevVelocity = now;
            slot.HasPrev = true;
            if (!had || (slot.ImpactCooldown > 0f && slot.ContactCooldown > 0f) || instance.LastStepTime <= 0f) continue;

            float prevSpeed = prev.Length();
            if (prevSpeed < touch) continue;
            var pose = _bepu.GetPose(slot.Body.Handle);
            Vector3 expected = prev + _bepu.GravityAt(pose.Position) * instance.LastStepTime;
            Vector3 dir = prev / prevSpeed;
            // What the surface did to the body this step, gravity removed. Only its part along the surface normal is the
            // blow: friction from a slide along the floor takes speed out too, but sideways, and does not hurt.
            Vector3 push = now - expected;
            float pushSpeed = push.Length();
            if (pushSpeed < touch || !_bepu.HasContact(slot.Body.Handle)) continue;
            // The sea slows a body down too, while its own limbs touch each other. That is no blow unless something solid is there.
            if (!FindSurface(pose.Position, dir, push / pushSpeed, out Vector3 normal, out var point) && _buoyancy.IsWet(slot.Body.Handle)) continue;
            float lost = Vector3.Dot(push, normal);
            if (lost < touch) continue;

            if (slot.ContactCooldown <= 0f)
            {
                slot.ContactCooldown = ImpactCooldown;
                _rigContacts.Add(new BodyContactEvent(instance.Rig, slot.Def.Bone, slot.Def.Zone, point, normal, lost));
            }
            if (slot.ImpactCooldown > 0f || prevSpeed < threshold || pushSpeed < threshold || lost < threshold) continue;

            float damage = ImpactDamageFor(instance, slot, ragdoll, lost, threshold);
            slot.ImpactCooldown = ImpactCooldown;
            var impact = new RagdollImpactEvent(instance.Rig, slot.Def.Bone, slot.Def.Zone, point, dir, lost, damage, normal);
            if (hardest is not { } h || damage > h.Damage)
            {
                if (hardest is { } prevHardest) others += prevHardest.Damage;
                hardest = impact;
            }
            else others += damage;
        }

        if (hardest is { } top)
        {
            _pendingImpacts.Add(top with { Damage = top.Damage + others * SpreadImpactShare });
            _rigContacts.RemoveAll(c => c.Bone == top.Bone); // the impact stands for it
        }
        BodyContactEvent.AddHardest(_rigContacts, _pendingContacts);
    }

    /// <summary>How far (m) from a body's centre the surface it hit is looked for.</summary>
    public float ImpactSurfaceSearch { get; set; } = 0.6f;

    /// <summary>
    /// The surface a body at <paramref name="center"/> just hit: a ray against the push it got (into the surface) and one
    /// along the way it was going; the nearer static hit gives the normal and the contact point. Against something that is
    /// not static geometry (another body, a prop) the push itself is the normal (its friction part is then counted too),
    /// and it returns false.
    /// </summary>
    private bool FindSurface(in Vector3D<double> center, Vector3 travel, Vector3 pushDir, out Vector3 normal, out Vector3D<double> point)
    {
        normal = pushDir;
        point = center;
        bool found = false;
        float best = float.MaxValue;
        if (_bepu.RaycastWorld(center, -pushDir, ImpactSurfaceSearch, out var a, includeKinematic: true) && a.Distance < best)
        {
            found = true; best = a.Distance; normal = a.Normal; point = center - (pushDir * a.Distance).ToDouble();
        }
        if (_bepu.RaycastWorld(center, travel, ImpactSurfaceSearch, out var b, includeKinematic: true) && b.Distance < best)
        {
            found = true; normal = b.Normal; point = center + (travel * b.Distance).ToDouble();
        }
        return found;
    }

    /// <summary>Impact damage for a body that hit at <paramref name="normalSpeed"/> (m/s along the surface normal).</summary>
    private float ImpactDamageFor(RagdollInstance instance, BodySlot slot, in RagdollComponent ragdoll, float normalSpeed, float threshold)
    {
        // Heavy parts (torso, hips, head) carry the blow; a hand or foot slapping the floor at speed hurts far less.
        float averageMass = instance.Profile.TotalMass / MathF.Max(1, instance.Slots.Count);
        float massWeight = Math.Clamp(slot.Mass / MathF.Max(0.1f, averageMass), 0.3f, 1.5f);
        float mult = (slot.Def.Zone is HitZone.Head or HitZone.Neck ? HeadImpactMultiplier : 1f) * massWeight;
        return MathF.Max(0f, normalSpeed - threshold) * MathF.Max(0f, ragdoll.ImpactDamage) * mult;
    }

    /// <summary>
    /// The animated body hit a surface as a ragdoll would (an air roll into the ground or a wall, a slam at speed): the
    /// part of the body nearest the surface takes an impact from the speed it carried along <paramref name="normal"/>
    /// (the surface's normal, out of it), with the same threshold and damage as a ragdoll body's impact. Raised with this
    /// system's impacts (damage, the mark on the skin). Returns the impact speed along the normal (0: too soft to count).
    /// </summary>
    public float SurfaceImpact(Entity rig, Vector3 velocity, Vector3 normal)
    {
        if (!TryGetRagdoll(rig, out var ragdoll) || normal.LengthSquared() < 1e-6f) return 0f;
        normal = Vector3.Normalize(normal);
        float speed = -Vector3.Dot(velocity, normal);
        if (speed < MathF.Max(0.5f, ragdoll.ImpactThreshold)) return 0f;
        // The ragdoll that takes it is usually requested this same frame and built at this system's next update.
        if (!RaiseSurfaceImpact(rig, velocity, normal)) _pendingSurfaceImpacts.Add((rig, velocity, normal, 3));
        return speed;
    }

    private readonly List<(Entity Rig, Vector3 Velocity, Vector3 Normal, int FramesLeft)> _pendingSurfaceImpacts = new();

    private void FlushSurfaceImpacts()
    {
        for (int i = _pendingSurfaceImpacts.Count - 1; i >= 0; i--)
        {
            var p = _pendingSurfaceImpacts[i];
            if (RaiseSurfaceImpact(p.Rig, p.Velocity, p.Normal) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig))
                _pendingSurfaceImpacts.RemoveAt(i);
            else _pendingSurfaceImpacts[i] = p with { FramesLeft = p.FramesLeft - 1 };
        }
    }

    private bool RaiseSurfaceImpact(Entity rig, Vector3 velocity, Vector3 normal)
    {
        if (!_instances.TryGetValue(rig, out var instance) || !TryGetRagdoll(rig, out var ragdoll)) return false;
        float speed = -Vector3.Dot(velocity, normal);
        float threshold = MathF.Max(0.5f, ragdoll.ImpactThreshold);

        BodySlot? lowest = null;
        double lowestAlong = double.MaxValue;
        foreach (var slot in instance.Slots)
        {
            if (!SkeletonHierarchy.IsAlive(slot.Bone)) continue;
            var center = BoneColliderMath.GetWorldPose(slot.Bone.Get<TransformComponent>().WorldMatrix, slot.Def).Center;
            double along = center.X * normal.X + center.Y * normal.Y + center.Z * normal.Z;
            if (along < lowestAlong) { lowestAlong = along; lowest = slot; }
        }
        if (lowest == null) return false;

        var pose = BoneColliderMath.GetWorldPose(lowest.Bone.Get<TransformComponent>().WorldMatrix, lowest.Def).Center;
        var point = pose;
        if (_bepu.RaycastWorld(pose, -normal, ImpactSurfaceSearch, out var hit, includeKinematic: true)) point = pose - (normal * hit.Distance).ToDouble();
        float damage = ImpactDamageFor(instance, lowest, ragdoll, speed, threshold);
        Vector3 dir = velocity.LengthSquared() > 1e-6f ? Vector3.Normalize(velocity) : -normal;
        lowest.ImpactCooldown = ImpactCooldown;
        _pendingImpacts.Add(new RagdollImpactEvent(rig, lowest.Def.Bone, lowest.Def.Zone, point, dir, speed, damage, normal));
        return true;
    }
}

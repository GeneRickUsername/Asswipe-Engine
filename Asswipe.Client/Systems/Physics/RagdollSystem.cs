using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Constraints;
using Silk.NET.Maths;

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
public sealed class RagdollSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;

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
    }

    public sealed class RagdollInstance
    {
        public Entity Rig;
        public RagdollProfilePrototype Profile = null!;
        public int Group;
        public readonly Dictionary<string, Entity> Bones = new(StringComparer.Ordinal);
        public readonly List<BodySlot> Slots = new();
        public readonly Dictionary<string, int> SlotByBone = new(StringComparer.Ordinal);
        /// <summary>Slots simulated as dynamic bodies in Partial mode.</summary>
        public readonly HashSet<int> PartialSet = new();
        public RagdollMode BuiltMode = RagdollMode.Animated;
        public ConstraintHandle? Balance;
        public int RootSlot = -1;
        /// <summary>Physics time stepped since the last update (for gravity compensation in impact detection).</summary>
        public float LastStepTime;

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

    public IReadOnlyDictionary<Entity, RagdollInstance> Instances => _instances;

    /// <summary>Head and neck impacts hurt this much more.</summary>
    public float HeadImpactMultiplier { get; set; } = 1.5f;

    /// <summary>Seconds before the same body can register another impact.</summary>
    public float ImpactCooldown { get; set; } = 0.25f;

    /// <summary>Share of the damage of the other bodies hitting in the same frame added to the hardest hit.</summary>
    public float SpreadImpactShare { get; set; } = 0.25f;

    /// <summary>Last impacts (tests, console).</summary>
    public readonly List<RagdollImpactEvent> RecentImpacts = new();

    private readonly List<RagdollImpactEvent> _pendingImpacts = new();

    /// <summary>Dynamic ragdoll bodies alive right now (all rigs).</summary>
    public int TotalDynamicBodies { get; private set; }

    public override void Update(float deltaTime)
    {
        PurgeDead();
        int dynamicBodies = 0;

        Core.World.Query(in _query, (Entity rig, ref RagdollComponent ragdoll) =>
        {
            _instances.TryGetValue(rig, out var instance);
            if (ragdoll.Mode == RagdollMode.Animated && instance == null)
                return; // the common case costs one dictionary lookup

            ragdoll.ModeTime += deltaTime;

            if (instance == null)
            {
                instance = CreateInstance(rig, ragdoll);
                if (instance == null)
                {
                    ragdoll.Mode = RagdollMode.Animated;
                    ragdoll.PhysicsWeight = 0f;
                    return;
                }
            }

            ReadAnimatedPoses(instance);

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
            if (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp && instance.RootSlot >= 0 && instance.Slots[instance.RootSlot].Exists)
            {
                ragdoll.RootBodyPosition = _bepu.GetPose(instance.Slots[instance.RootSlot].Body.Handle).Position.ToDouble();
                ragdoll.HasRootBody = true;
            }
            else ragdoll.HasRootBody = false;

            Reconcile(instance, ragdoll);
            bool dead = rig.Has<DeadComponent>();
            if (dead) ragdoll.Consciousness = 0f;
            DetectImpacts(instance, ragdoll, deltaTime);
            float step = _bepu.PeekStepTime(deltaTime);
            DriveBodies(instance, ragdoll, step, dead);
            instance.LastStepTime = step;
            dynamicBodies += instance.DynamicBodyCount;
        });

        TotalDynamicBodies = dynamicBodies;
        FlushPendingImpulses();

        // Raised outside the query: damage handlers add components (structural changes).
        for (int i = 0; i < _pendingImpacts.Count; i++)
        {
            var impact = _pendingImpacts[i];
            RecentImpacts.Add(impact);
            if (RecentImpacts.Count > 32) RecentImpacts.RemoveAt(0);
            EventBus.Send(ref impact);
        }
        _pendingImpacts.Clear();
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

    private readonly List<(Entity Rig, Vector3 Velocity, int FramesLeft)> _pendingVelocities = new();

    /// <summary>
    /// Gives every dynamic body of the rig this linear velocity (a character that was moving when it went ragdoll keeps
    /// its momentum). Waits a few frames for bodies that are about to be created.
    /// </summary>
    public void QueueVelocity(Entity rig, Vector3 velocity)
    {
        if (!SetVelocity(rig, velocity)) _pendingVelocities.Add((rig, velocity, 4));
    }

    private bool SetVelocity(Entity rig, Vector3 velocity)
    {
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        bool any = false;
        foreach (var s in instance.Slots)
        {
            if (!s.Exists || s.Body.Kinematic) continue;
            _bepu.SetVelocity(s.Body.Handle, new BodyVelocity(velocity, Vector3.Zero));
            s.PrevVelocity = velocity;
            any = true;
        }
        return any;
    }

    private void FlushPendingImpulses()
    {
        for (int i = _pendingVelocities.Count - 1; i >= 0; i--)
        {
            var p = _pendingVelocities[i];
            if (SetVelocity(p.Rig, p.Velocity) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig))
                _pendingVelocities.RemoveAt(i);
            else
                _pendingVelocities[i] = p with { FramesLeft = p.FramesLeft - 1 };
        }

        for (int i = _pendingImpulses.Count - 1; i >= 0; i--)
        {
            var p = _pendingImpulses[i];
            if (ApplyImpulse(p.Rig, p.Bone, p.Impulse, p.Point) || p.FramesLeft <= 1 || !SkeletonHierarchy.IsAlive(p.Rig))
                _pendingImpulses.RemoveAt(i);
            else
                _pendingImpulses[i] = p with { FramesLeft = p.FramesLeft - 1 };
        }
    }

    /// <summary>Rigs currently in <paramref name="mode"/> (requested this frame or already simulated).</summary>
    public int CountInMode(RagdollMode mode)
    {
        int n = 0;
        Core.World.Query(in _query, (ref RagdollComponent r) => { if (r.Mode == mode) n++; });
        return n;
    }

    /// <summary>Linear speed of the simulated root body (pelvis), 0 when none.</summary>
    public float RootBodySpeed(Entity rig)
    {
        if (!_instances.TryGetValue(rig, out var instance) || instance.RootSlot < 0) return 0f;
        var s = instance.Slots[instance.RootSlot];
        return s.Exists ? _bepu.GetVelocity(s.Body.Handle).Linear.Length() : 0f;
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

        // Rigs without any animation layer are not re-posed by AnimationEvaluationSystem; give them a neutral base layer so
        // the rest pose is restored next frame instead of leaving the bones where the ragdoll dropped them.
        if (!rig.Has<AnimationComponent>()) AddComponent(rig, new AnimationComponent());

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

        var s = instance.Slots[slot];
        if (!s.Exists || s.Body.Kinematic)
            return false;

        _bepu.ApplyImpulse(s.Body.Handle, impulse, worldPoint.ToFloat());
        return true;
    }

    /// <summary>World pose of the simulated root body (pelvis), e.g. to stand the character up where it fell.</summary>
    public bool TryGetRootBodyPose(Entity rig, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_instances.TryGetValue(rig, out var instance) || instance.RootSlot < 0) return false;
        var s = instance.Slots[instance.RootSlot];
        if (!s.Exists) return false;
        var pose = _bepu.GetPose(s.Body.Handle);
        position = pose.Position.ToDouble();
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

    private RagdollInstance? CreateInstance(Entity rig, in RagdollComponent ragdoll)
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
            instance.Slots.Add(new BodySlot
            {
                Def = def,
                Bone = bone,
                Mass = MathF.Max(0.2f, profile.TotalMass * MathF.Max(0f, def.MassFraction) / fractionSum)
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
        _instances[rig] = instance;
        return instance;
    }

    private void DestroyInstance(RagdollInstance instance)
    {
        DestroyBodies(instance);
        _instances.Remove(instance.Rig);
    }

    private void DestroyBodies(RagdollInstance instance)
    {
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
        bool changed = false;

        for (int i = 0; i < instance.Slots.Count; i++)
        {
            var slot = instance.Slots[i];
            bool dynamic = full || instance.PartialSet.Contains(i);
            bool anchor = !full && !dynamic && IsAnchor(instance, i);
            bool wanted = dynamic || anchor;

            if (wanted && !slot.Exists)
            {
                var pose = new RigidPose(slot.Animated.Center.ToFloat(), slot.Animated.Rotation);
                slot.Body = _bepu.AddColliderBody(slot.Def, pose, slot.Mass, kinematic: !dynamic, instance.Group);
                slot.Exists = true;
                slot.HasPrev = false;
                changed = true;
            }
            else if (!wanted && slot.Exists)
            {
                if (slot.Joint != null) { _bepu.RemoveRagdollJoint(slot.Joint); slot.Joint = null; }
                foreach (var other in instance.Slots)
                    if (other.Joint != null && other.Parent == i) { _bepu.RemoveRagdollJoint(other.Joint); other.Joint = null; }
                _bepu.RemoveColliderBody(ref slot.Body);
                slot.Exists = false;
                changed = true;
            }
            else if (slot.Exists && slot.Body.Kinematic == dynamic)
            {
                _bepu.SetKinematic(ref slot.Body, !dynamic);
                slot.HasPrev = false;
                changed = true;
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
                var pivot = slot.Bone.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
                var joint = RestJoint(instance, slot, parent, out var restRelative);
                slot.Joint = _bepu.AddRagdollJoint(parent.Body.Handle, slot.Body.Handle, pivot, slot.AnimatedBoneRotation, joint, restRelative);
            }
            else if (!needJoint && slot.Joint != null)
            {
                _bepu.RemoveRagdollJoint(slot.Joint);
                slot.Joint = null;
            }
        }

        // Balance servo on the root body (Active only).
        bool wantBalance = ragdoll.Mode == RagdollMode.Active && instance.RootSlot >= 0 && instance.Slots[instance.RootSlot].Exists;
        if (wantBalance && instance.Balance == null)
            instance.Balance = _bepu.AddBalanceServo(instance.Slots[instance.RootSlot].Body.Handle, instance.Slots[instance.RootSlot].Animated.Rotation, 0f);
        else if (!wantBalance && instance.Balance is { } b)
        {
            _bepu.RemoveConstraint(b);
            instance.Balance = null;
        }

        if (changed) instance.BuiltMode = ragdoll.Mode;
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

        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists) continue;

            if (slot.Body.Kinematic)
            {
                _bepu.DriveKinematic(slot.Body.Handle, new RigidPose(slot.Animated.Center.ToFloat(), slot.Animated.Rotation), dt);
                continue;
            }

            if (slot.Joint == null || slot.Parent < 0) continue;
            var parent = instance.Slots[slot.Parent];
            Quaternion target = Quaternion.Concatenate(slot.Animated.Rotation, Quaternion.Inverse(parent.Animated.Rotation));
            float torque = TorquePerKg * slot.Mass * muscle * scale * MathF.Max(0f, slot.Def.Joint.Strength);
            _bepu.SetJointMotor(slot.Joint, target, torque);
        }

        if (instance.Balance is { } balance && instance.RootSlot >= 0)
        {
            var root = instance.Slots[instance.RootSlot];
            float torque = instance.Profile.TotalMass * 25f * Math.Clamp(ragdoll.Balance, 0f, 1f) * muscle * scale;
            _bepu.SetBalanceServo(balance, root.Animated.Rotation, torque);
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
        if ((root.Animated.Center.ToFloat() - rootPose.Position).LengthSquared() > 4f) return; // thrown or fallen: motors only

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
            Vector3 error = slot.Animated.Center.ToFloat() - pose.Position;
            Vector3 accel = error * k - velocity.Linear * c - gravity;

            float maxAccel = (isRoot ? 2.5f : 1.5f) * g * match + 0.01f;
            float len = accel.Length();
            if (len > maxAccel) accel *= maxAccel / len;
            _bepu.ApplyImpulse(slot.Body.Handle, accel * slot.Mass * dt, pose.Position);
        }
    }

    /// <summary>
    /// A body that lost a lot of speed in one frame while touching something hit a surface: queues a
    /// <see cref="RagdollImpactEvent"/> with damage from the rig's impact settings.
    /// </summary>
    private void DetectImpacts(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        float threshold = MathF.Max(0.5f, ragdoll.ImpactThreshold);
        // One event per rig per frame: the hardest-hit body, plus a share of the others (a flat landing spreads the blow).
        RagdollImpactEvent? hardest = null;
        float others = 0f;
        foreach (var slot in instance.Slots)
        {
            slot.ImpactCooldown = MathF.Max(0f, slot.ImpactCooldown - dt);
            if (!slot.Exists || slot.Body.Kinematic) { slot.HasPrev = false; continue; }

            Vector3 now = _bepu.GetVelocity(slot.Body.Handle).Linear;
            Vector3 prev = slot.PrevVelocity;
            bool had = slot.HasPrev;
            slot.PrevVelocity = now;
            slot.HasPrev = true;
            if (!had || slot.ImpactCooldown > 0f || instance.LastStepTime <= 0f) continue;

            float prevSpeed = prev.Length();
            if (prevSpeed < threshold) continue;
            var pose = _bepu.GetPose(slot.Body.Handle);
            Vector3 expected = prev + _bepu.GravityAt(pose.Position) * instance.LastStepTime;
            Vector3 dir = prev / prevSpeed;
            float lost = -Vector3.Dot(now - expected, dir);
            if (lost < threshold || !_bepu.HasContact(slot.Body.Handle)) continue;

            // Heavy parts (torso, hips, head) carry the blow; a hand or foot slapping the floor at speed hurts far less.
            float averageMass = instance.Profile.TotalMass / MathF.Max(1, instance.Slots.Count);
            float massWeight = Math.Clamp(slot.Mass / MathF.Max(0.1f, averageMass), 0.3f, 1.5f);
            float mult = (slot.Def.Zone is HitZone.Head or HitZone.Neck ? HeadImpactMultiplier : 1f) * massWeight;
            float damage = (lost - threshold) * MathF.Max(0f, ragdoll.ImpactDamage) * mult;
            slot.ImpactCooldown = ImpactCooldown;
            var impact = new RagdollImpactEvent(instance.Rig, slot.Def.Bone, slot.Def.Zone, pose.Position.ToDouble(), dir, lost, damage);
            if (hardest is not { } h || damage > h.Damage)
            {
                if (hardest is { } prevHardest) others += prevHardest.Damage;
                hardest = impact;
            }
            else others += damage;
        }

        if (hardest is { } top)
            _pendingImpacts.Add(top with { Damage = top.Damage + others * SpreadImpactShare });
    }
}

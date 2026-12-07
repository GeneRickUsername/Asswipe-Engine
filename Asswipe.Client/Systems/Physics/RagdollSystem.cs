using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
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
                DestroyInstance(instance);
                return;
            }

            Reconcile(instance, ragdoll);
            DriveBodies(instance, ragdoll, _bepu.PeekStepTime(deltaTime));
            dynamicBodies += instance.DynamicBodyCount;
        });

        TotalDynamicBodies = dynamicBodies;
        FlushPendingImpulses();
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

    private void FlushPendingImpulses()
    {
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
                slot.Joint = _bepu.AddRagdollJoint(parent.Body.Handle, slot.Body.Handle, pivot, slot.AnimatedBoneRotation, slot.Def.Joint);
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

    private void DriveBodies(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        float muscle = ragdoll.Mode switch
        {
            RagdollMode.Limp => 0f,
            RagdollMode.Partial => 1f,
            _ => Math.Clamp(ragdoll.Muscle, 0f, 1f)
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
    }
}

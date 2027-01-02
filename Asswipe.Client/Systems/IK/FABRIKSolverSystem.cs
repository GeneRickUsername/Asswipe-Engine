using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Systems.IK;

public readonly record struct BeforeGripSolveEvent(Entity Rig);

/// <summary>
/// Solves every <see cref="FabrikChainSpec"/> on rigs with a <see cref="FabrikChainSourceComponent"/>.
///
/// Per chain:
/// <list type="number">
/// <item>Resolve bones by name through the rig's parent-child hierarchy, then walk <see cref="ParentComponent"/> links from the
/// effector up to the source bone (or <see cref="FabrikChainSpec.MaxChainLength"/> hops).</item>
/// <item>Compute fresh world positions/rotations from local transforms (WorldMatrix may be a frame old here) and express
/// positions relative to the chain root, so the float solver keeps precision far from the origin.</item>
/// <item>Run <see cref="FabrikSolver"/>, with joint limits in the forward pass.</item>
/// <item>Write the result back as <em>local rotations</em> only: each bone is turned by the shortest arc that takes its old
/// child direction onto the solved one, then converted into its (already solved) parent's space. Local positions are never
/// rewritten, so bone lengths, scale and the chain root's attachment are preserved exactly.</item>
/// <item>Propagate world matrices for the chain root's subtree immediately.</item>
/// </list>
/// Chains that cannot be resolved (skeleton not loaded yet, bone renamed, entity dead) are skipped and retried, never removed.
/// </summary>
public sealed partial class FABRIKSolverSystem : EntitySystem
{
    [Dependency] private Asswipe.Client.Systems.Animation.AnimationEvaluationSystem _cadence = default!;
    private const int MaxDefaultChainHops = 16;

    private readonly QueryDescription _sourceQueryDesc = new QueryDescription()
        .WithAll<FabrikChainSourceComponent, TransformComponent>();

    private sealed class RigCache
    {
        public Entity SkeletonRoot = Entity.Null;
        public readonly Dictionary<string, Entity> Bones = new(StringComparer.Ordinal);
    }

    // Keyed by Entity (id + version) so a recycled id never reads another rig's bones.
    private readonly Dictionary<Entity, RigCache> _rigCaches = new();
    private readonly HashSet<string> _reportedFailures = new(StringComparer.Ordinal);
    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _tempChain = new(16);
    private readonly List<Entity> _deadRigs = new();

    private Vector3[] _positions = new Vector3[16];
    private Vector3[] _initialPositions = new Vector3[16];
    private float[] _lengths = new float[16];
    private Quaternion[] _worldRotations = new Quaternion[16];
    private FabrikJointLimit[] _limits = new FabrikJointLimit[16];
    private Quaternion[] _restLocals = new Quaternion[16];
    private readonly RigMap<Quaternion> _restLocalCache = new();

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    /// <summary>
    /// What the solver did on one chain of <see cref="WatchedRig"/> this frame, in its own solver frame (world-aligned,
    /// relative to <see cref="Origin"/>): the joint limits it used (hinge axes already turned into that frame), the pose
    /// it started from and the one it produced. Read-only diagnostics for the IK Constraints Editor; recording it does
    /// not change the solve.
    /// </summary>
    public sealed class ChainSolveRecord
    {
        public int Count;
        public Vector3D<double> Origin;
        public Vector3[] Start = Array.Empty<Vector3>();
        public Vector3[] Solved = Array.Empty<Vector3>();
        public FabrikJointLimit[] Limits = Array.Empty<FabrikJointLimit>();
        public Entity[] Bones = Array.Empty<Entity>();
        public Vector3 Target;
        /// <summary>Solved bend-plane normal of a two-bone chain (the axis the middle joint flexed about); zero for FABRIK.</summary>
        public Vector3 BendNormal;
        /// <summary>Where the source bone's limit is measured from (its starting direction), and the end bone's solved
        /// direction (its own axis; zero when it has no target rotation).</summary>
        public Vector3 RootReference;
        public Vector3 EndDirection;
        public float TotalLength;
        public FabrikSolver.Result Result;
        /// <summary><see cref="FABRIKSolverSystem.SolveCount"/> when this was recorded (stale when older).</summary>
        public long Frame;

        public Vector3D<double> World(int i, bool solved = true) => Origin + (solved ? Solved[i] : Start[i]).ToDouble();
    }

    /// <summary>Rig whose chain solves are recorded into <see cref="WatchedChains"/> (Entity.Null = none).</summary>
    public Entity WatchedRig = Entity.Null;
    private readonly List<ChainSolveRecord> _watched = new();
    /// <summary>One record per chain of <see cref="WatchedRig"/>, by chain index.</summary>
    public IReadOnlyList<ChainSolveRecord> WatchedChains => _watched;
    /// <summary>Counts solver updates (frames).</summary>
    public long SolveCount { get; private set; }

    public override void Update(float deltaTime)
    {
        SolveCount++;
        // Collect first so nothing a solve triggers can disturb the query iteration.
        _rigs.Clear();
        Core.World.Query(in _sourceQueryDesc, (Entity rig) => _rigs.Add(rig));

        foreach (var rigEntity in _rigs)
        {
            if (SkeletonHierarchy.IsAlive(rigEntity) && rigEntity.Has<RagdollComponent>())
            {
                ref readonly var rd = ref rigEntity.Get<RagdollComponent>();
                if (rd.PhysicsOwnsPose || (rd.Mode == RagdollMode.Active && rd.PhysicsWeight >= 1f && !rd.HoldRoot && rd.Balance <= 0.01f))
                    continue;
            }
            if (!_cadence.Deferred(rigEntity) && !_cadence.SkipSecondaryIk(rigEntity)) SolveRigChains(rigEntity, presentation: true);
        }

        PurgeDeadRigs();
    }

    /// <summary>
    /// Solves one rig's chains now, on its current bones (the active-ragdoll balance calls it in Physics, before RagdollSystem
    /// reads the pose for its joint servos, so the servos track the base pose plus the IK). Same rules as the PostPhysics
    /// pass: locked chains are left as posed, partly locked ones eased back toward the pose.
    /// </summary>
    public void SolveRig(Entity rigEntity) => SolveRigChains(rigEntity);

    private void SolveRigChains(Entity rigEntity, bool presentation = false)
    {
        if (!SkeletonHierarchy.IsAlive(rigEntity) || !rigEntity.Has<FabrikChainSourceComponent>()) return;

        ref var source = ref rigEntity.Get<FabrikChainSourceComponent>();
        if (source.Chains == null || source.Chains.Count == 0) return;

        // Solve each chain once, deferring world-matrix propagation to ONE single rig propagation at the end
        // (only propagating intermediate chains when a later grip pass explicitly depends on torso/primary grip).
        bool hasStage1Or2 = false;
        bool hasStage2 = false;
        for (int i = 0; i < source.Chains.Count; i++)
        {
            var c = source.Chains[i];
            if (c.Claimed && c.RigidGrip)
            {
                hasStage1Or2 = true;
                if (c.SupportGrip) hasStage2 = true;
            }
        }
        Vector3D<double> correction = default;
        bool anySolved = SolvePass(rigEntity, 0, ref correction, propagateNow: hasStage1Or2);
        if (presentation && hasStage1Or2)
        {
            var ev = new BeforeGripSolveEvent(rigEntity);
            EventBus.Send(ref ev);
        }
        if (hasStage1Or2) anySolved |= SolvePass(rigEntity, 1, ref correction, propagateNow: hasStage2);
        if (hasStage2) anySolved |= SolvePass(rigEntity, 2, ref correction, propagateNow: false);

        // Single final subtree propagation for the entire rig after all chains have been solved once!
        if (anySolved)
        {
            Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rigEntity, out Entity p)
                ? SkeletonHierarchy.ComputeWorldMatrix(p)
                : Matrix4X4<double>.Identity;
            SkeletonHierarchy.PropagateWorldMatrices(rigEntity, parentWorld);
        }
    }

    private bool SolvePass(Entity rigEntity, int pass, ref Vector3D<double> correction, bool propagateNow)
    {
        ref var source = ref rigEntity.Get<FabrikChainSourceComponent>();
        if (source.Chains == null) return false;
        bool solvedAny = false;
        for (int i = 0; i < source.Chains.Count; i++)
        {
            var spec = source.Chains[i];
            int stage = !spec.Claimed || !spec.RigidGrip ? 0 : spec.SupportGrip ? 2 : 1;
            if (stage != pass) continue;

            if (!TryEnsureResolvedChain(rigEntity, ref spec))
            {
                ReportOnce(rigEntity, spec, "could not be resolved (missing bones or no parent link between them); retrying");
                source.Chains[i] = spec;
                continue;
            }

            // Step 3 of the pose pipeline (secondary IK) on top of the baked, lerped pose. A chain the pose owns
            // (PoseLock 1) is left exactly as animated; a partly locked one is blended inline without a second propagation.
            float lockWeight = spec.EffectiveLock;
            LastLocks[(rigEntity, spec.EndEffectorBone)] = lockWeight;
            if (lockWeight >= 0.999f) { source.Chains[i] = spec; continue; }
            if (lockWeight > 0.001f) SnapshotChain(spec.ResolvedEntities);
            // Recompute the wrist from the actual contact point on each joint-limit iteration.
            var original = spec.EffectorSocketPosition;
            if (spec.Claimed && spec.ContactOffset is { } offset) spec.EffectorSocketPosition = offset;
            var requested = spec.TargetPosition;
            if (stage == 2) spec.TargetPosition += correction;
            bool hadPole = spec.HasPole;
            var originalPole = spec.PolePosition;
            spec.GripPole = null;
            SolveChain(rigEntity, ref spec, rigEntity == WatchedRig ? i : -1, propagateSubtree: false);
            solvedAny = true;
            if (stage != 0 && spec.HasPole) spec.GripPole = spec.PolePosition;
            spec.HasPole = hadPole;
            spec.PolePosition = originalPole;
            if (lockWeight > 0.001f) BlendTowardSnapshotInline(spec.ResolvedEntities, lockWeight);
            if (propagateNow && spec.ResolvedEntities is { Count: > 0 } sub)
            {
                Matrix4X4<double> pw = SkeletonHierarchy.TryGetParent(sub[0], out Entity sp)
                    ? SkeletonHierarchy.ComputeWorldMatrix(sp)
                    : Matrix4X4<double>.Identity;
                SkeletonHierarchy.PropagateWorldMatrices(sub[0], pw);
            }
            if (stage == 1 && spec.TargetIsSocket && spec.ResolvedEntities is { Count: > 0 } links)
            {
                var hand = links[^1];
                var actual = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation()
                    + Vector3.Transform(spec.EffectorSocketPosition, ComputeWorldRotation(hand)).ToDouble();
                correction = actual - requested;
            }
            spec.TargetPosition = requested;
            spec.EffectorSocketPosition = original;
            source.Chains[i] = spec;
        }
        return solvedAny;
    }

    /// <summary>The lock each chain was solved with last frame, by (rig, effector bone) (tests, debug).</summary>
    public readonly RigMap<(Entity Rig, string Bone), float> LastLocks = new(k => k.Rig);

    private Quaternion[] _snapshot = new Quaternion[16];

    private void SnapshotChain(List<Entity> chain)
    {
        if (_snapshot.Length < chain.Count) _snapshot = new Quaternion[chain.Count * 2];
        for (int i = 0; i < chain.Count; i++) _snapshot[i] = SafeNormalize(chain[i].Get<TransformComponent>().Rotation);
    }

    /// <summary>Slerps the solved local rotations back toward the animated ones by <paramref name="weight"/> inline (no extra propagation).</summary>
    private void BlendTowardSnapshotInline(List<Entity> chain, float weight)
    {
        for (int i = 0; i < chain.Count; i++)
        {
            ref var t = ref chain[i].Get<TransformComponent>();
            t.Rotation = Quaternion.Normalize(Quaternion.Slerp(SafeNormalize(t.Rotation), _snapshot[i], weight));
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Chain resolution
    // ---------------------------------------------------------------------------------------------------------

    private bool TryEnsureResolvedChain(Entity rigEntity, ref FabrikChainSpec spec)
    {
        spec.ResolvedEntities ??= new List<Entity>(8);

        if (spec.IsResolved && IsChainValid(spec.ResolvedEntities))
            return true;

        spec.IsResolved = false;
        spec.ResolvedEntities.Clear();

        if (string.IsNullOrWhiteSpace(spec.EndEffectorBone))
            return false;

        var cache = GetRigCache(rigEntity);
        bool hasSourceBone = !string.IsNullOrWhiteSpace(spec.SourceBone);

        if (!TryLookup(rigEntity, cache, spec.EndEffectorBone, out Entity effectorBone))
            return false;

        Entity sourceBone = Entity.Null;
        if (hasSourceBone && !TryLookup(rigEntity, cache, spec.SourceBone, out sourceBone))
            return false;

        // Walk ParentComponent links from the effector towards the source bone.
        _tempChain.Clear();
        Entity current = effectorBone;
        // A named source bone wins over the hop count: the chain runs up to it (a stale hop count from the editor used to
        // cut the walk short, so the source was never reached and the chain silently stopped solving).
        int maxHops = hasSourceBone || spec.MaxChainLength <= 0 ? MaxDefaultChainHops : spec.MaxChainLength;

        for (int hop = 0; hop <= maxHops; hop++)
        {
            if (!SkeletonHierarchy.IsAlive(current) || !current.Has<TransformComponent>() || current == rigEntity)
                break;

            _tempChain.Add(current);

            if (hasSourceBone && current == sourceBone)
                break;

            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent) || _tempChain.Contains(parent))
                break;

            current = parent;
        }

        if (hasSourceBone && (_tempChain.Count == 0 || _tempChain[^1] != sourceBone))
            return false; // source is not an ancestor of the effector (within the hop budget)

        if (_tempChain.Count < 2)
            return false;

        // A held source bone is where the chain hangs from: it stays as posed, the chain starts at its child.
        if (spec.HoldSource && _tempChain.Count > 2) _tempChain.RemoveAt(_tempChain.Count - 1);

        _tempChain.Reverse(); // Source/Root (0) -> End-Effector (N-1)
        spec.ResolvedEntities.AddRange(_tempChain);
        spec.IsResolved = true;
        return true;
    }

    private RigCache GetRigCache(Entity rigEntity)
    {
        if (!_rigCaches.TryGetValue(rigEntity, out var cache))
        {
            cache = new RigCache();
            _rigCaches[rigEntity] = cache;
        }

        // Rebuild when the skeleton was replaced (e.g. mesh reload) or never built.
        Entity skeletonRoot = rigEntity.Has<SkeletonComponent>() ? rigEntity.Get<SkeletonComponent>().RootBone : Entity.Null;
        if (cache.Bones.Count == 0 || cache.SkeletonRoot != skeletonRoot || !SkeletonHierarchy.IsAlive(cache.SkeletonRoot) && skeletonRoot != Entity.Null)
            Rebuild(rigEntity, cache, skeletonRoot);

        return cache;
    }

    private void Rebuild(Entity rigEntity, RigCache cache, Entity skeletonRoot)
    {
        cache.SkeletonRoot = skeletonRoot;
        int duplicates = SkeletonHierarchy.BuildBoneNameMap(rigEntity, cache.Bones);
        if (duplicates > 0)
            LogWarning($"Rig #{rigEntity.Id} has {duplicates} duplicate bone names; IK uses the first in hierarchy order.");
    }

    private bool TryLookup(Entity rigEntity, RigCache cache, string boneName, out Entity bone)
    {
        if (cache.Bones.TryGetValue(boneName, out bone) && IsUsableBone(bone, rigEntity))
            return true;

        // Stale entry (bone despawned / re-parented away): rebuild once from the hierarchy and retry.
        Rebuild(rigEntity, cache, cache.SkeletonRoot);
        return cache.Bones.TryGetValue(boneName, out bone) && IsUsableBone(bone, rigEntity);
    }

    private static bool IsUsableBone(Entity bone, Entity rigEntity) =>
        SkeletonHierarchy.IsAlive(bone) && bone != rigEntity && bone.Has<TransformComponent>() && bone.Has<BoneComponent>();

    private static bool IsChainValid(List<Entity> chain)
    {
        if (chain.Count < 2) return false;

        for (int i = 0; i < chain.Count; i++)
        {
            Entity e = chain[i];
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<TransformComponent>())
                return false;

            // The chain must still be linked parent -> child; a re-parented bone invalidates it.
            if (i > 0 && (!SkeletonHierarchy.TryGetParent(e, out Entity parent) || parent != chain[i - 1]))
                return false;
        }

        return true;
    }

    private void PurgeDeadRigs()
    {
        if (_rigCaches.Count == 0) return;

        _deadRigs.Clear();
        foreach (var rig in _rigCaches.Keys)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<FabrikChainSourceComponent>())
                _deadRigs.Add(rig);
        }

        foreach (var rig in _deadRigs)
            _rigCaches.Remove(rig);
    }

    private void ReportOnce(Entity rig, in FabrikChainSpec spec, string what)
    {
        string key = $"{rig.Id}:{rig.Version}:{spec.SourceBone}->{spec.EndEffectorBone}";
        if (_reportedFailures.Add(key))
            LogWarning($"IK chain '{spec.SourceBone}' -> '{spec.EndEffectorBone}' on entity #{rig.Id} {what}.");
    }

    // ---------------------------------------------------------------------------------------------------------
    // Solve
    // ---------------------------------------------------------------------------------------------------------

    private void SolveChain(Entity rigEntity, ref FabrikChainSpec spec, int watchIndex = -1, bool propagateSubtree = true)
    {
        var chain = spec.ResolvedEntities;
        int n = chain.Count;
        EnsureCapacity(n);

        // Fresh world transforms (do not trust WorldMatrix: animation may have changed locals this frame).
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(chain[0]);
        if (!SkeletonHierarchy.IsFinite(rootWorld)) return;

        Vector3D<double> origin = rootWorld.GetTranslation();
        Quaternion parentOfRootRotation = SkeletonHierarchy.TryGetParent(chain[0], out Entity rootParent)
            ? ComputeWorldRotation(rootParent)
            : Quaternion.Identity;

        Quaternion parentRotation = parentOfRootRotation;
        Matrix4X4<double> world = rootWorld;
        for (int i = 0; i < n; i++)
        {
            // Chain entities are linked parent -> child, so each world matrix builds on the previous one.
            if (i > 0) world = chain[i].Get<TransformComponent>().LocalMatrix * world;
            if (!SkeletonHierarchy.IsFinite(world)) return;

            _positions[i] = (world.GetTranslation() - origin).ToFloat();
            _initialPositions[i] = _positions[i];

            Quaternion local = SafeNormalize(chain[i].Get<TransformComponent>().Rotation);
            _worldRotations[i] = Quaternion.Concatenate(local, parentRotation);
            parentRotation = _worldRotations[i];

            _limits[i] = TryGetConstraint(rigEntity, chain[i], out var constraint)
                ? FabrikJointLimit.From(constraint, _worldRotations[i])
                : default;
            _restLocals[i] = _limits[i].UsesRestFrame ? RestLocalRotation(chain[i]) : Quaternion.Identity;
        }
        FabrikSolver.PrepareRestFrames(_limits.AsSpan(0, n), _positions.AsSpan(0, n), _worldRotations.AsSpan(0, n), _restLocals.AsSpan(0, n), parentOfRootRotation);

        float totalLength = FabrikSolver.MeasureLengths(_positions.AsSpan(0, n), _lengths);
        if (totalLength <= FabrikSolver.Epsilon)
        {
            ReportOnce(rigEntity, spec, "has zero length (all joints coincide); skipped");
            return;
        }

        if (!double.IsFinite(spec.TargetPosition.X) || !double.IsFinite(spec.TargetPosition.Y) || !double.IsFinite(spec.TargetPosition.Z))
            return;

        Vector3 target = (spec.TargetPosition - origin).ToFloat();

        // The baked elbow carries the authored pole through shuffle, chest motion and mirroring.
        // Derive it from this pose only. An explicit runtime pole always wins.
        if (spec.RigidGrip && !spec.HasPole && n >= 3)
        {
            var shoulder = _positions[n - 3];
            var bend = _positions[n - 2] - shoulder;
            if (FabrikSolver.TryNormalize(_positions[n - 1] - shoulder, out var axis))
                bend -= axis * Vector3.Dot(bend, axis);
            if (bend.LengthSquared() > 0.0004f)
            {
                spec.HasPole = true;
                spec.PolePosition = origin + (shoulder + Vector3.Normalize(bend) * 0.45f).ToDouble();
            }
        }

        if (n == 3 && spec.Solver != IKSolverKind.Fabrik)
        {
            SolveTwoBoneChain(rigEntity, ref spec, chain, origin, target, parentOfRootRotation, rootParent, totalLength, watchIndex, propagateSubtree);
            return;
        }

        // FABRIK path: a socket target still moves the effector so its socket lands on the target.
        Quaternion? effectorWorld = EffectorTargetRotation(in spec);
        Vector3 aimTarget = target;
        if (effectorWorld.HasValue && spec.TargetIsSocket)
            aimTarget -= Vector3.Transform(spec.EffectorSocketPosition, effectorWorld.Value);

        // Collect rig body-avoidance capsules for 4-bone human arms (clavicle + upper_arm + forearm + hand) too,
        // not only 3-bone chains, so defensive intercepts and FABRIK reaches never clip forearms through the ribcage!
        _capsules.Clear();
        if (spec.AvoidBody)
        {
            CollectCapsules(rigEntity, origin, ComputeWorldRotation(rigEntity));
            if (_capsules.Count > 0)
            {
                float armRad = MathF.Max(0.042f, spec.LimbRadius);
                Span<Asswipe.Shared.Animation.TorsoCapsule> caps = stackalloc Asswipe.Shared.Animation.TorsoCapsule[Math.Min(_capsules.Count, 8)];
                for (int ci = 0; ci < caps.Length; ci++)
                    caps[ci] = new Asswipe.Shared.Animation.TorsoCapsule(_capsules[ci].A, _capsules[ci].B, _capsules[ci].Radius);
                aimTarget = Asswipe.Shared.Animation.TorsoAvoidance.PushPointOutOfCapsules(aimTarget, armRad, caps, forwardBias: 0f);
            }
        }
        var avoid4 = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_capsules);

        // The source bone's limit is measured from where the chain starts out (the animated or rest pose).
        _rootReference = _limits[0].Type != IKConstraintType.None ? _initialPositions[1] - _initialPositions[0] : Vector3.Zero;
        var result = FabrikSolver.Solve(
            _positions.AsSpan(0, n),
            _lengths.AsSpan(0, n - 1),
            aimTarget,
            spec.Iterations,
            spec.Tolerance,
            _limits.AsSpan(0, n),
            _rootReference,
            spec.DistributeBend,
            spec.HasPole ? (spec.PolePosition - origin).ToFloat() : null);

        if (result == FabrikSolver.Result.Skipped)
            return;

        if (spec.HasPole && double.IsFinite(spec.PolePosition.X))
            FabrikSolver.ApplyPole(_positions.AsSpan(0, n), (spec.PolePosition - origin).ToFloat());

        // A clavicle makes a human arm a four-joint chain. Keep its FABRIK shoulder
        // placement, then close the elbow analytically against the actual wrist target whenever a pole, rigid grip,
        // or body-avoidance capsule is active.
        if ((spec.RigidGrip || spec.HasPole || !avoid4.IsEmpty) && n > 3 && _limits[n - 2] is { Type: IKConstraintType.Hinge, AllowTwist: true } elbow &&
            (Vector3.DistanceSquared(_positions[n - 1], aimTarget) > spec.Tolerance * spec.Tolerance || !avoid4.IsEmpty))
        {
            var settings = new FabrikSolver.TwoBoneSettings
            {
                MinBend = MathF.Max(0f, elbow.MinHingeRadians),
                MaxBend = MathF.Max(elbow.MaxHingeRadians, -elbow.MinHingeRadians),
                LimbRadius = MathF.Max(0.042f, spec.LimbRadius),
                KeepCurrentPlane = true,
                HasPole = spec.HasPole,
                Pole = (spec.PolePosition - origin).ToFloat()
            };
            var arm = _positions.AsSpan(n - 3, 3);
            result = FabrikSolver.SolveTwoBone(arm, _lengths.AsSpan(n - 3, 2), aimTarget,
                settings, avoid4, spec.Tolerance, out _);
        }

        // The end bone's limit: its rotation (from the target) against the last link.
        if (!spec.RigidGrip) effectorWorld = LimitEnd(rigEntity, chain, n, effectorWorld);
        target = aimTarget;

        if (watchIndex >= 0) Record(watchIndex, chain, n, origin, target, Vector3.Zero, totalLength, result);

        ApplySolvedRotations(chain, n, parentOfRootRotation, effectorWorld);

        if (propagateSubtree)
        {
            Matrix4X4<double> rootParentWorld = SkeletonHierarchy.IsAlive(rootParent)
                ? SkeletonHierarchy.ComputeWorldMatrix(rootParent)
                : Matrix4X4<double>.Identity;
            SkeletonHierarchy.PropagateWorldMatrices(chain[0], rootParentWorld);
        }
    }

    private void Record(int index, List<Entity> chain, int n, Vector3D<double> origin, Vector3 target, Vector3 bendNormal, float totalLength, FabrikSolver.Result result)
    {
        while (_watched.Count <= index) _watched.Add(new ChainSolveRecord());
        var r = _watched[index];
        if (r.Solved.Length < n)
        {
            r.Start = new Vector3[n];
            r.Solved = new Vector3[n];
            r.Limits = new FabrikJointLimit[n];
            r.Bones = new Entity[n];
        }
        r.Count = n;
        r.Origin = origin;
        for (int i = 0; i < n; i++)
        {
            r.Start[i] = _initialPositions[i];
            r.Solved[i] = _positions[i];
            r.Limits[i] = _limits[i];
            r.Bones[i] = chain[i];
        }
        r.Target = target;
        r.BendNormal = bendNormal;
        r.RootReference = _rootReference;
        r.EndDirection = _endDirection;
        r.TotalLength = totalLength;
        r.Result = result;
        r.Frame = SolveCount;
    }

    private Vector3 _rootReference, _endDirection;

    /// <summary>
    /// The end bone's limit: with a target rotation, the end bone's own axis is held within its cone or hinge range of the
    /// last link (the hinge axis in the end bone's frame at the target rotation). Without one the end bone keeps its pose.
    /// Sets <see cref="_endDirection"/> for the editor.
    /// </summary>
    private Quaternion? LimitEnd(Entity rigEntity, List<Entity> chain, int n, Quaternion? effectorWorld)
    {
        _endDirection = Vector3.Zero;
        if (!effectorWorld.HasValue || n < 2) return effectorWorld;
        Vector3 axisLocal = EffectorAxisLocal(chain[n - 1]);
        if (axisLocal == Vector3.Zero) axisLocal = Vector3.UnitY; // a bone points along its local +Y
        Vector3 dir = Vector3.Transform(axisLocal, effectorWorld.Value);
        _endDirection = dir;
        if (_limits[n - 1].Type == IKConstraintType.None || !TryGetConstraint(rigEntity, chain[n - 1], out var c)) return effectorWorld;
        if (!FabrikSolver.TryNormalize(_positions[n - 1] - _positions[n - 2], out var last) || !FabrikSolver.TryNormalize(dir, out dir)) return effectorWorld;
        // Hinge and cone axes ride on the target rotation; an anatomical joint's rest frame hangs from the solved last link.
        var limit = _limits[n - 1].UsesRestFrame ? _limits[n - 1] : FabrikJointLimit.From(c, effectorWorld.Value);
        _limits[n - 1] = limit;
        Vector3 limited = FabrikSolver.ConstrainDirection(last, dir, limit);
        if (!FabrikSolver.IsFinite(limited)) return effectorWorld;
        _endDirection = limited;
        if (Vector3.Dot(limited, dir) > 1f - 1e-6f) return effectorWorld;
        return Quaternion.Normalize(Quaternion.Concatenate(effectorWorld.Value, FabrikSolver.FromToRotation(dir, limited)));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<IKBoneConstraint>, Dictionary<string, IKJointConstraintComponent>> ConstraintCache = new();

    /// <summary>Per-bone <see cref="IKJointConstraintComponent"/> first, then O(1)-cached lookup into the rig's name-keyed list.</summary>
    internal static bool TryGetConstraint(Entity rigEntity, Entity bone, out IKJointConstraintComponent constraint)
    {
        if (bone.Has<IKJointConstraintComponent>())
        {
            constraint = bone.Get<IKJointConstraintComponent>();
            return true;
        }

        constraint = default;
        var list = rigEntity.Get<FabrikChainSourceComponent>().Constraints;
        if (list == null || list.Count == 0 || !bone.Has<BoneComponent>()) return false;

        string name = bone.Get<BoneComponent>().BoneName;
        var map = ConstraintCache.GetValue(list, static entries =>
        {
            var dict = new Dictionary<string, IKJointConstraintComponent>(entries.Count, StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
                if (!string.IsNullOrEmpty(entries[i].BoneName))
                    dict[entries[i].BoneName] = entries[i].ToComponent();
            return dict;
        });
        return map.TryGetValue(name, out constraint);
    }

    private void ApplySolvedRotations(List<Entity> chain, int n, Quaternion parentOfRootRotation, Quaternion? effectorWorld)
    {
        Quaternion solvedParentWorld = parentOfRootRotation;

        for (int i = 0; i < n; i++)
        {
            ref var transform = ref chain[i].Get<TransformComponent>();
            Quaternion newWorld;

            if (i < n - 1)
            {
                // Turn the bone by the shortest arc from its old child direction to the solved one (both world-aligned).
                Vector3 oldDir = _initialPositions[i + 1] - _initialPositions[i];
                Vector3 newDir = _positions[i + 1] - _positions[i];
                Quaternion delta = FabrikSolver.FromToRotation(oldDir, newDir);
                newWorld = Quaternion.Concatenate(_worldRotations[i], delta);
            }
            else if (effectorWorld.HasValue)
            {
                newWorld = effectorWorld.Value;
            }
            else
            {
                // Effector keeps its local rotation; its world rotation follows the solved parent.
                newWorld = Quaternion.Concatenate(SafeNormalize(transform.Rotation), solvedParentWorld);
            }

            // local = world relative to the already-solved parent: world = local then parentWorld.
            Quaternion local = SafeNormalize(Quaternion.Concatenate(newWorld, Quaternion.Inverse(solvedParentWorld)));
            // Anatomical joints inside the chain keep their twist range (the end bone's twist is its target's).
            if (i < n - 1 && _limits[i].UsesRestFrame)
                local = FabrikSolver.ClampTwist(local, _restLocals[i], _limits[i].TwistMin, _limits[i].TwistMax);
            if (FabrikSolver.IsFinite(local))
                transform.Rotation = local;

            solvedParentWorld = Quaternion.Concatenate(SafeNormalize(transform.Rotation), solvedParentWorld);
        }
    }

    /// <summary>World rotation from local rotations up the hierarchy (ignores scale, robust to shear).</summary>
    internal static Quaternion ComputeWorldRotation(Entity entity)
    {
        Quaternion q = Quaternion.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
                q = Quaternion.Concatenate(q, SafeNormalize(current.Get<TransformComponent>().Rotation));

            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        return SafeNormalize(q);
    }

    internal static Quaternion SafeNormalize(Quaternion q)
    {
        float lenSq = q.LengthSquared();
        return lenSq > 1e-12f && float.IsFinite(lenSq) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private void EnsureCapacity(int count)
    {
        if (_positions.Length >= count) return;

        int size = Math.Max(count, _positions.Length * 2);
        _positions = new Vector3[size];
        _initialPositions = new Vector3[size];
        _lengths = new float[size];
        _worldRotations = new Quaternion[size];
        _limits = new FabrikJointLimit[size];
        _restLocals = new Quaternion[size];
    }

    /// <summary>
    /// A bone's rest rotation relative to its parent bone, from the two bind matrices (mesh space): what anatomical joint
    /// limits are measured from. Identity when either bone has no bind pose.
    /// </summary>
    internal Quaternion RestLocalRotation(Entity bone)
    {
        if (_restLocalCache.TryGetValue(bone, out var cached)) return cached;
        Quaternion result = Quaternion.Identity;
        if (BindRotation(bone, out var child) && SkeletonHierarchy.TryGetParent(bone, out Entity parent) && BindRotation(parent, out var parentBind))
            result = SafeNormalize(Quaternion.Concatenate(child, Quaternion.Inverse(parentBind)));
        _restLocalCache[bone] = result;
        return result;
    }

    private static bool BindRotation(Entity bone, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        if (!SkeletonHierarchy.IsAlive(bone) || !bone.Has<BoneComponent>()) return false;
        var inverseBind = bone.Get<BoneComponent>().InverseBindMatrix;
        if (!Matrix4x4.Invert(inverseBind, out var bind) || !Matrix4x4.Decompose(bind, out _, out var r, out _)) return false;
        rotation = SafeNormalize(r);
        return FabrikSolver.IsFinite(rotation);
    }
}

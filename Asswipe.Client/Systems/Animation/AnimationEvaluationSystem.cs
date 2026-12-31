using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The single place a rig's skeleton pose is evaluated each frame. The pipeline is
/// <b>pose IK and bake</b> -> <b>pose lerp</b> -> <b>secondary IK</b>:
/// <list type="number">
/// <item>Bake: every <see cref="PosePrototype"/> a layer asks for is solved once for this rig into a full list of (bone,
/// transform) entries (<see cref="BakedPose"/>; authored effectors solved with FABRIK there and then) and cached until the
/// pose or the skeleton changes (<see cref="BakedPoseSet"/>, on the event as <see cref="PoseEvaluationEvent.Baked"/>).</item>
/// <item>Lerp: the layers below interpolate between baked poses (curves, springs) in bone space.</item>
/// <item>Secondary IK: FABRIKSolverSystem then runs on the committed pose for world-grounded work only (feet on the ground,
/// bracing, grips, clutching). Chains the pose owns are locked (<see cref="FabrikChainSpec.PoseLock"/>) and not solved.</item>
/// </list>
/// Per rig:
/// <list type="number">
/// <item>Seed the working bones from the rig's cached <em>rest</em> pose (captured once when the skeleton appears), so
/// last frame's IK result never feeds back into this frame's pose.</item>
/// <item>Base layer: <see cref="AnimationComponent"/>'s current pose crossfading to its target pose (cached
/// <see cref="PosePrototype"/>s from <see cref="PoseCache"/>, non-linear <see cref="PoseBlendSettings"/>).</item>
/// <item><see cref="PoseEvaluationEvent"/> per <see cref="PoseEvaluationStage"/>: Locomotion (gait pose sequences),
/// OverlayPose (maneuvers, attacks, sneak, fight), OverlayAdditive (look, balance, hit reactions), Priority, IkTargets (locomotion places FABRIK targets from the final pose).</item>
/// <item>Commit the working bones as local transforms and refresh the rig's world matrices directly.</item>
/// </list>
/// Order: Main / -50, i.e. after ProceduralLocomotionSystem advanced phases (PrePhysics) and before
/// TransformRecursionSystem (Main / 0); FABRIKSolverSystem (PostPhysics / 0) then solves on top of the committed pose,
/// and SkinningPaletteSystem (PostPhysics / 100) builds the palette from the result.
/// </summary>
public sealed partial class AnimationEvaluationSystem : EntitySystem
{
    [Dependency] private PoseCache _poses = default!;
    [Dependency] private Asswipe.Shared.Systems.TransformRecursionSystem _transforms = default!;

    private sealed class RigState
    {
        public Entity SkeletonRoot = Entity.Null;
        public readonly List<Entity> Bones = new();
        public readonly Dictionary<string, Entity> ByName = new(StringComparer.Ordinal);
        public readonly List<string> BoneNames = new();
        public readonly Dictionary<string, BonePoseSample> Rest = new(StringComparer.Ordinal);
        public BonePoseSample[] BasePose = [];
        public readonly RigSkeleton Skeleton = new();
        public BakedPoseSet? Baked;
        public long AliveCheckedFrame = -1;
    }

    private readonly record struct ArchetypeBakeKey(int BoneCount, string FirstBone, string LastBone, int ConstraintCount, float ScaleX, float ScaleY, float ScaleZ);
    private readonly Dictionary<ArchetypeBakeKey, BakedPoseSet> _sharedBakes = new();
    private readonly Dictionary<Entity, RigState> _rigStates = new();
    private readonly Dictionary<string, BonePoseSample> _workingBones = new(StringComparer.Ordinal);
    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _deadRigs = new();
    private readonly List<Entity> _scratch = new();
    private readonly QueryDescription _animatedQuery = new QueryDescription()
        .WithAll<ChildrenComponent>()
        .WithAny<AnimationComponent, ProceduralLocomotionComponent, AnimationSneakComponent, AnimationFightComponent, AnimatedRigComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Before TransformRecursionSystem (Order 0) so committed bone poses propagate the same frame.</summary>
    public override int Order => -50;

    /// <summary>Number of rigs evaluated last frame (profiling / tests).</summary>
    public int EvaluatedRigs { get; private set; }
    public int PhysicsPoses { get; private set; }
    public double LayersMs, CommitMs, TargetsMs;

    public override void Update(float deltaTime)
    {
        SkeletonHierarchy.AdvanceFrame();
        EvaluatedRigs = PhysicsPoses = 0;
        LayersMs = CommitMs = TargetsMs = 0;
        if (deltaTime <= 0f || !float.IsFinite(deltaTime)) return;

        // Collect first: event handlers may add components (structural changes) to the rig.
        _rigs.Clear();
        Core.World.Query(in _animatedQuery, (Entity rig) => _rigs.Add(rig));

        BeginCadence(deltaTime);
        _optional.Clear();
        foreach (var rig in _rigs)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            // Fully limp bones are posed by physics, including while falling.
            if (rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().PhysicsOwnsPose) { PhysicsPoses++; continue; }
            float elapsed = deltaTime;
            if (Due(rig, ref elapsed)) EvaluateRig(rig, elapsed);
        }

        RunOptional();
        PurgeDeadRigs();
    }

    /// <summary>Evaluates one rig now (also used by the Animation Editor preview and tests).</summary>
    public bool EvaluateRig(Entity rootEntity, float deltaTime)
    {
        var state = GetRigState(rootEntity);
        if (state == null) return false;

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        // 1. Rest pose
        state.Skeleton.Rest.AsSpan().CopyTo(state.BasePose);
        bool published = false;

        // 2. Base layer (skipped on procedural locomotion rigs, which synthesize directly from rest pose).
        AnimationGraphPrototype? graph = null;
        if (rootEntity.Has<AnimationComponent>() && !rootEntity.Has<ProceduralLocomotionComponent>())
        {
            ref var anim = ref rootEntity.Get<AnimationComponent>();
            graph = anim.Graph.IsValid ? Proto.TryIndex<AnimationGraphPrototype>(anim.Graph.Id!) : null;
            EvaluateBaseLayer(ref anim, graph, deltaTime, state, ref published);
        }
        if (!published) PublishBase(state);

        // 3. Layers through the event, in a fixed order
        var ev = new PoseEvaluationEvent(rootEntity, deltaTime, PoseEvaluationStage.Locomotion, _poses, _workingBones, state.Rest, graph, state.Baked) { RigBones = state.ByName };
        EventBus.Send(ref ev);
        if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

        ev = ev with { Stage = PoseEvaluationStage.OverlayPose };
        EventBus.Send(ref ev);
        if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

        BlendRecoverySnapshot(rootEntity, in ev);

        ev = ev with { Stage = PoseEvaluationStage.OverlayAdditive };
        EventBus.Send(ref ev);
        if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

        ev = ev with { Stage = PoseEvaluationStage.Priority };
        EventBus.Send(ref ev);
        if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

        // 4. Commit before IK targets are placed, so target code reading bone transforms sees the final pose.
        LayersMs += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = System.Diagnostics.Stopwatch.GetTimestamp();
        Commit(rootEntity, state);
        CommitMs += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        // Distant/off-screen AI rigs already have pre-baked effectors in their poses: skip redundant world-IK target stages!
        if (!SkipSecondaryIk(rootEntity))
        {
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            ReleaseClaims(rootEntity);

            ev = ev with { Stage = PoseEvaluationStage.IkTargets };
            EventBus.Send(ref ev);
            if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

            ev = ev with { Stage = PoseEvaluationStage.IkOverrides };
            EventBus.Send(ref ev);
            if (!SkeletonHierarchy.IsAlive(rootEntity)) return false;

            ev = ev with { Stage = PoseEvaluationStage.IkPriority };
            EventBus.Send(ref ev);

            TargetsMs += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        EvaluatedRigs++;
        return true;
    }

    // Named overlays retain the event API. Publish once after the indexed blend.
    private void PublishBase(RigState state)
    {
        _workingBones.Clear();
        for (int i = 0; i < state.BasePose.Length; i++)
            _workingBones.Add(state.BoneNames[i], state.BasePose[i]);
    }

    private void EvaluateBaseLayer(ref AnimationComponent anim, AnimationGraphPrototype? graph, float deltaTime, RigState state, ref bool published)
    {
        if (!anim.CurrentPose.IsValid && graph != null)
            anim.CurrentPose = graph.EntryPose;

        // Graph trigger -> transition
        if (!string.IsNullOrEmpty(anim.PendingTrigger))
        {
            var node = graph?.FindNode(anim.CurrentPose);
            var trigger = anim.PendingTrigger;
            var transition = node?.Transitions.Find(t => string.Equals(t.Trigger, trigger, StringComparison.OrdinalIgnoreCase));
            if (transition != null)
                anim.Play(transition.TargetPose, transition.BlendDuration, transition.OverrideBlend ? transition.Blend : null);
            anim.PendingTrigger = null;
        }

        if (anim.IsPlaying)
        {
            anim.Phase += deltaTime * (graph?.FindNode(anim.CurrentPose)?.PhaseSpeed ?? 1f);

            if (anim.TargetPose.IsValid && !anim.TargetPose.Equals(anim.CurrentPose))
            {
                bool done;
                if (anim.ActiveBlend.IsTimeDomain)
                {
                    // Spring towards 1: eases in, may overshoot (damping < 1), and settles; finish once at rest near 1.
                    SpringDamper.Step(ref anim.BlendAlpha, ref anim.BlendVelocity, 1f, anim.ActiveBlend.Frequency, anim.ActiveBlend.DampingRatio, deltaTime);
                    done = MathF.Abs(1f - anim.BlendAlpha) < 0.002f && MathF.Abs(anim.BlendVelocity) < 0.01f;
                }
                else
                {
                    anim.BlendAlpha = Math.Clamp(anim.BlendAlpha + deltaTime / MathF.Max(anim.BlendDuration, 0.001f), 0f, 1f);
                    done = anim.BlendAlpha >= 1f;
                }

                if (done)
                {
                    anim.CurrentPose = anim.TargetPose;
                    anim.TargetPose = default;
                    anim.BlendAlpha = 0f;
                    anim.BlendVelocity = 0f;
                }
            }
        }

        float baseWeight = Math.Clamp(anim.Weight, 0f, 1f);
        if (baseWeight <= 0.0001f) return;

        // Lerp straight from one baked pose to the other (every bone either pose owns), shaped by the blend curve.
        var baked = state.Baked;
        BakedPose? from = baked != null && baked.TryGet(anim.CurrentPose, out var f) ? f : null;
        BakedPose? to = anim.TargetPose.IsValid && anim.BlendAlpha != 0f && baked != null && baked.TryGet(anim.TargetPose, out var t) ? t : null;
        if (baked != null && (from != null || to != null))
        {
            float w = to == null ? 0f : anim.ActiveBlend.IsTimeDomain ? anim.BlendAlpha : anim.ActiveBlend.Evaluate(anim.BlendAlpha);
            if (from != null && to != null) PoseBaking.BlendIndexed(state.BasePose, baked.Skeleton, from, to, w, baseWeight);
            else PoseBaking.BlendIndexed(state.BasePose, baked.Skeleton, null, from ?? to, 1f, from != null ? baseWeight : w * baseWeight);
            return;
        }

        PublishBase(state);
        published = true;
        if (_poses.TryGet(anim.CurrentPose, out var fromPose))
            PoseMath.BlendPoseIntoWorking(_workingBones, fromPose, baseWeight);

        if (anim.TargetPose.IsValid && anim.BlendAlpha != 0f && _poses.TryGet(anim.TargetPose, out var toPose))
        {
            float w = anim.ActiveBlend.IsTimeDomain ? anim.BlendAlpha : anim.ActiveBlend.Evaluate(anim.BlendAlpha);
            PoseMath.BlendPoseIntoWorking(_workingBones, toPose, w * baseWeight);
        }
    }

    /// <summary>
    /// Out of a ragdoll (or a hit): the snapshot of the pose the body lay in (<see cref="AnimationFightComponent.TemporaryRecoveryPose"/>,
    /// captured by <see cref="CaptureCurrentSnapshot"/>) goes over every OverlayPose layer (the get-up key, the turn onto the
    /// floor, the foot plant, the tilt, attacks), so the first frame is exactly that pose and the get-up grows out of it as
    /// the snapshot's weight decays (AnimationFightSystem), eased so the body leaves the lying pose slowly. The one place
    /// it is applied; additive layers (look, flinch, balance) go on top.
    /// </summary>
    private static void BlendRecoverySnapshot(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<AnimationFightComponent>()) return;
        var fight = rig.Get<AnimationFightComponent>();
        if (fight.TemporaryRecoveryPose == null || fight.Weight <= 1e-4f) return;
        float w = Math.Clamp(fight.Weight, 0f, 1f);
        ev.Blend(fight.TemporaryRecoveryPose, w * w * (3f - 2f * w));
    }

    /// <summary>Captures the rig's current local bone transforms as a pose (e.g. a hit-recovery snapshot).</summary>
    public CompiledPose CaptureCurrentSnapshot(Entity rootEntity, string snapshotName, float blendDuration = 0.2f)
    {
        var samples = new Dictionary<string, BonePoseSample>(StringComparer.Ordinal);
        PoseAuthoring.CaptureLocal(rootEntity, samples);
        return CompiledPose.FromSamples(snapshotName, samples, blendDuration);
    }

    /// <summary>The rest pose cached for <paramref name="rootEntity"/> (null before its skeleton exists).</summary>
    public IReadOnlyDictionary<string, BonePoseSample>? GetRestPose(Entity rootEntity) => GetRigState(rootEntity)?.Rest;

    /// <summary>The rig's baked poses (null before its skeleton exists).</summary>
    public BakedPoseSet? GetBakedPoses(Entity rootEntity) => GetRigState(rootEntity)?.Baked;

    /// <summary>Forgets the cached rest pose so it is re-captured from the skeleton's current locals (editor "reset").</summary>
    public void InvalidateRig(Entity rootEntity) => _rigStates.Remove(rootEntity);

    // ---------------------------------------------------------------------------------------------------------
    // Rig state: bone list + rest pose, rebuilt only when the skeleton changes
    // ---------------------------------------------------------------------------------------------------------

    private RigState? GetRigState(Entity rootEntity)
    {
        Entity skeletonRoot = rootEntity.Has<SkeletonComponent>() ? rootEntity.Get<SkeletonComponent>().RootBone : Entity.Null;

        if (_rigStates.TryGetValue(rootEntity, out var state) && state.SkeletonRoot == skeletonRoot)
        {
            if (state.AliveCheckedFrame == SkeletonHierarchy.FrameStamp)
                return state;
            if (AreBonesAlive(state))
            {
                state.AliveCheckedFrame = SkeletonHierarchy.FrameStamp;
                return state;
            }
        }

        if (rootEntity.Has<SkeletonComponent>() && !SkeletonHierarchy.IsAlive(skeletonRoot))
            return null; // skeleton component without a live hierarchy yet

        state ??= new RigState();
        state.SkeletonRoot = skeletonRoot;
        state.Bones.Clear();
        state.BoneNames.Clear();
        state.Rest.Clear();
        state.ByName.Clear();

        _scratch.Clear();
        SkeletonHierarchy.CollectSubtree(rootEntity, _scratch, includeRoot: false, bonesOnly: true);
        foreach (var bone in _scratch)
        {
            if (!bone.Has<TransformComponent>()) continue;
            string name = bone.Get<BoneComponent>().BoneName;
            if (string.IsNullOrEmpty(name) || state.Rest.ContainsKey(name)) continue; // first bone in hierarchy order owns a duplicated name

            state.ByName.Add(name, bone);
            state.Bones.Add(bone);
            state.BoneNames.Add(name);
            state.Rest[name] = PoseAuthoring.ToSample(bone.Get<TransformComponent>());
        }

        if (state.Bones.Count == 0)
        {
            _rigStates.Remove(rootEntity);
            return null;
        }

        BuildSkeleton(rootEntity, state);
        _rigStates[rootEntity] = state;
        return state;
    }

    /// <summary>The bake's view of the rig: parents by index, rest locals, top bones' armature matrices, joint limits.</summary>
    private void BuildSkeleton(Entity rootEntity, RigState state)
    {
        int n = state.Bones.Count;
        var parents = new int[n];
        var rest = new BonePoseSample[n];
        var top = new System.Numerics.Matrix4x4[n];
        var index = new Dictionary<Entity, int>(n);
        for (int i = 0; i < n; i++) index[state.Bones[i]] = i;
        var empty = new Dictionary<string, BonePoseSample>();
        for (int i = 0; i < n; i++)
        {
            rest[i] = state.Rest[state.BoneNames[i]];
            parents[i] = -1;
            top[i] = System.Numerics.Matrix4x4.Identity;
            if (SkeletonHierarchy.TryGetParent(state.Bones[i], out Entity parent) && index.TryGetValue(parent, out int p) && p < i)
                parents[i] = p;
            else if (SkeletonHierarchy.IsAlive(parent) && parent != rootEntity)
                top[i] = RigPoseMath.CharMatrix(rootEntity, parent, empty);
        }

        state.Skeleton.Build(state.BoneNames, parents, rest, top);
        state.BasePose = new BonePoseSample[n];
        state.Skeleton.RootScale = rootEntity.Has<TransformComponent>() ? rootEntity.Get<TransformComponent>().Scale : Vector3.One;
        state.Skeleton.Constraints.Clear();
        if (rootEntity.Has<FabrikChainSourceComponent>() && rootEntity.Get<FabrikChainSourceComponent>().Constraints is { } list)
            foreach (var c in list)
                if (!string.IsNullOrEmpty(c.BoneName)) state.Skeleton.Constraints[c.BoneName] = c.ToComponent();
        for (int i = 0; i < n; i++)
            if (state.Bones[i].Has<IKJointConstraintComponent>())
                state.Skeleton.Constraints[state.BoneNames[i]] = state.Bones[i].Get<IKJointConstraintComponent>();

        var bakeKey = new ArchetypeBakeKey(
            n,
            n > 0 ? state.BoneNames[0] : string.Empty,
            n > 0 ? state.BoneNames[n - 1] : string.Empty,
            state.Skeleton.Constraints.Count,
            MathF.Round(state.Skeleton.RootScale.X, 3),
            MathF.Round(state.Skeleton.RootScale.Y, 3),
            MathF.Round(state.Skeleton.RootScale.Z, 3));
        if (!_sharedBakes.TryGetValue(bakeKey, out var sharedBake))
        {
            sharedBake = new BakedPoseSet(state.Skeleton, _poses, id => Proto.TryIndex<PosePrototype>(id));
            _sharedBakes[bakeKey] = sharedBake;
        }
        state.Baked = sharedBake;
        state.AliveCheckedFrame = SkeletonHierarchy.FrameStamp;
    }

    /// <summary>Clears last frame's target claims (and nothing else) before this frame's IK layers run.</summary>
    private static void ReleaseClaims(Entity rootEntity)
    {
        if (!rootEntity.Has<FabrikChainSourceComponent>()) return;
        var chains = rootEntity.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!chains[i].Claimed) continue;
            var c = chains[i];
            c.Claimed = false;
            c.ContactOffset = null;
            c.RigidGrip = c.SupportGrip = false;
            chains[i] = c;
        }
    }

    private static bool AreBonesAlive(RigState state)
    {
        if (state.Bones.Count == 0) return false;
        foreach (var bone in state.Bones)
            if (!SkeletonHierarchy.IsAlive(bone)) return false;
        return true;
    }

    private void Commit(Entity rootEntity, RigState state)
    {
        for (int i = 0; i < state.Bones.Count; i++)
        {
            if (!_workingBones.TryGetValue(state.BoneNames[i], out var sample))
                continue;

            Entity bone = state.Bones[i];
            ref var tr = ref bone.Get<TransformComponent>();
            if (IsFinite(sample.Position))
                tr.Position = new Vector3D<double>(sample.Position.X, sample.Position.Y, sample.Position.Z);
            if (IsFinite(sample.Rotation) && sample.Rotation.LengthSquared() > 1e-12f)
            {
                tr.Rotation = Quaternion.Normalize(sample.Rotation);
            }
            if (IsFinite(sample.Scale))
                tr.Scale = sample.Scale;
        }

        // Refresh world matrices of the whole rig now instead of tagging every bone with TransformDirtyComponent
        // (an archetype move per bone per frame). If the rig root itself is dirty, TransformRecursionSystem still
        // re-propagates it at Order 0 with identical results.
        Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rootEntity, out Entity parent)
            ? SkeletonHierarchy.ComputeWorldMatrix(parent)
            : Matrix4X4<double>.Identity;
        SkeletonHierarchy.PropagateWorldMatrices(rootEntity, parentWorld);
        _transforms.ClearDirty(rootEntity);
        if (rootEntity.Has<TransformDirtyComponent>()) RemoveComponent<TransformDirtyComponent>(rootEntity);
    }

    private void PurgeDeadRigs()
    {
        if (_rigStates.Count == 0) return;

        _deadRigs.Clear();
        foreach (var rig in _rigStates.Keys)
            if (!SkeletonHierarchy.IsAlive(rig)) _deadRigs.Add(rig);

        foreach (var rig in _deadRigs)
            _rigStates.Remove(rig);
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}

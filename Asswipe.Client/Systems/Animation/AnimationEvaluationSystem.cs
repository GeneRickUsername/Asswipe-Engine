using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Definitions.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

public sealed partial class AnimationEvaluationSystem : EntitySystem
{
    [Dependency] private AnimationGraphRepository _graphs = default!;

    private readonly Dictionary<string, AnimationPoseGraphAsset> _graphCache = new();
    private readonly Dictionary<string, BonePoseSample> _workingBones = new();
    private readonly List<Entity> _bones = new();

    private readonly QueryDescription _animatedQuery = new QueryDescription()
        .WithAll<AnimationComponent, ChildrenComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Before TransformRecursionSystem (Order 0) so committed bone poses propagate the same frame.</summary>
    public override int Order => -50;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;

        Core.World.Query(in _animatedQuery, (Entity rootEntity, ref AnimationComponent anim, ref ChildrenComponent children) =>
        {
            if (string.IsNullOrWhiteSpace(anim.GraphId) || children.Entities == null)
                return;

            if (!_graphCache.TryGetValue(anim.GraphId, out var graph))
            {
                graph = _graphs.Load(anim.GraphId);
                _graphCache[anim.GraphId] = graph;
            }

            if (string.IsNullOrEmpty(anim.CurrentPoseName))
                anim.CurrentPoseName = graph.EntryPose;

            // 1. Evaluate graph trigger transitions
            if (!string.IsNullOrEmpty(anim.PendingTrigger))
            {
                var currentPoseName = anim.CurrentPoseName;
                var pendingTrigger = anim.PendingTrigger;
                var node = graph.Nodes.Find(n => string.Equals(n.PoseName, currentPoseName, StringComparison.OrdinalIgnoreCase));
                var transition = node?.Transitions.Find(t => string.Equals(t.Trigger, pendingTrigger, StringComparison.OrdinalIgnoreCase));
                if (transition != null)
                {
                    anim.TargetPoseName = transition.TargetPose;
                    anim.BlendDuration = MathF.Max(transition.BlendDuration, 0.001f);
                    anim.BlendAlpha = 0f;
                    anim.IsPlaying = true;
                }
                anim.PendingTrigger = null;
            }

            // 2. Advance blend & phase
            if (anim.IsPlaying)
            {
                var currentPoseName = anim.CurrentPoseName;
                var currentNode = graph.Nodes.Find(n => string.Equals(n.PoseName, currentPoseName, StringComparison.OrdinalIgnoreCase));
                anim.Phase += deltaTime * (currentNode?.PhaseSpeed ?? 1f);

                if (!string.IsNullOrEmpty(anim.TargetPoseName) && anim.TargetPoseName != currentPoseName)
                {
                    anim.BlendAlpha = Math.Clamp(anim.BlendAlpha + deltaTime / MathF.Max(anim.BlendDuration, 0.001f), 0f, 1f);
                    if (anim.BlendAlpha >= 1f)
                    {
                        anim.CurrentPoseName = anim.TargetPoseName;
                        anim.TargetPoseName = string.Empty;
                        anim.BlendAlpha = 0f;
                    }
                }
            }

            // 3. Seed _workingBones from current child transforms, then apply base pose / locomotion
            // Bones are found through the parent-child hierarchy (any depth), not just the root's direct children.
            _workingBones.Clear();
            _bones.Clear();
            SkeletonHierarchy.CollectSubtree(rootEntity, _bones, includeRoot: false, bonesOnly: true);
            SeedFromCurrentSkeleton(_bones);

            var fromPose = FindPose(graph, anim.CurrentPoseName);
            var toPose = !string.IsNullOrEmpty(anim.TargetPoseName) ? FindPose(graph, anim.TargetPoseName) : null;

            if (fromPose != null)
            {
                PoseMath.BlendPoseIntoWorking(_workingBones, fromPose, 1f);
                if (toPose != null && anim.BlendAlpha > 0f)
                    PoseMath.BlendPoseIntoWorking(_workingBones, toPose, anim.BlendAlpha);
            }

            // Overlay speed-driven walk/run stride cycle if AnimationMoveComponent is present
            if (rootEntity.Has<AnimationMoveComponent>())
            {
                ref var move = ref rootEntity.Get<AnimationMoveComponent>();
                ApplyLocomotionCycle(graph, ref move, deltaTime, _workingBones);
            }

            // 4. Fire first-come-first-served modifier event (Sneak, Fight, Hit Recovery, etc.)
            var evalEvent = new PoseEvaluationEvent(rootEntity, deltaTime, graph, _workingBones);
            EventBus.Send(ref evalEvent);

            // 5. Commit resolved working bones back to child entities
            CommitToSkeleton(_bones);
        });
    }

    public PoseDefinition CaptureCurrentSnapshot(Entity rootEntity, string snapshotName, float blendDuration = 0.2f)
    {
        var pose = new PoseDefinition { Name = snapshotName, BlendDuration = blendDuration };
        var bones = new List<Entity>();
        SkeletonHierarchy.CollectSubtree(rootEntity, bones, includeRoot: false, bonesOnly: true);

        foreach (var child in bones)
        {
            if (!child.IsAlive() || !child.Has<BoneComponent>() || !child.Has<TransformComponent>())
                continue;

            string boneName = child.Get<BoneComponent>().BoneName;
            if (string.IsNullOrWhiteSpace(boneName))
                continue;

            var tr = child.Get<TransformComponent>();

            pose.Bones.Add((new BoneComponent
            {
                BoneName = boneName
            },
            new TransformComponent
            {
                Position = new Vector3D<double>((float)tr.Position.X, (float)tr.Position.Y, (float)tr.Position.Z),
                Rotation = new Quaternion((float)tr.Rotation.X, (float)tr.Rotation.Y, (float)tr.Rotation.Z, (float)tr.Rotation.W),
                Scale = new Vector3((float)tr.Scale.X, (float)tr.Scale.Y, (float)tr.Scale.Z)
            }));
        }

        return pose;
    }

    private void SeedFromCurrentSkeleton(List<Entity> bones)
    {
        foreach (var child in bones)
        {
            if (!child.IsAlive() || !child.Has<BoneComponent>() || !child.Has<TransformComponent>())
                continue;

            string boneName = child.Get<BoneComponent>().BoneName;
            if (string.IsNullOrEmpty(boneName) || _workingBones.ContainsKey(boneName))
                continue; // first bone in hierarchy order owns a duplicated name

            var tr = child.Get<TransformComponent>();

            _workingBones[boneName] = new BonePoseSample
            {
                Position = new Vector3((float)tr.Position.X, (float)tr.Position.Y, (float)tr.Position.Z),
                Rotation = new Quaternion((float)tr.Rotation.X, (float)tr.Rotation.Y, (float)tr.Rotation.Z, (float)tr.Rotation.W),
                Scale = new Vector3((float)tr.Scale.X, (float)tr.Scale.Y, (float)tr.Scale.Z)
            };
        }
    }

    private void ApplyLocomotionCycle(
        AnimationPoseGraphAsset graph,
        ref AnimationMoveComponent move,
        float deltaTime,
        Dictionary<string, BonePoseSample> workingBones)
    {
        if (move.CurrentSpeed <= 0.05f) return;

        float runFactor = move.RunSpeed > move.WalkSpeed
            ? Math.Clamp((move.CurrentSpeed - move.WalkSpeed) / (move.RunSpeed - move.WalkSpeed), 0f, 1f)
            : 0f;

        float freq = MathF.Max(move.StrideFrequency, 0.1f) * (1f + runFactor * 0.65f);
        float cycleAlpha = 0.5f - 0.5f * MathF.Cos(move.CurrentSpeed * freq * deltaTime * MathF.Tau);

        var walkA = FindPose(graph, move.WalkPoseA);
        var walkB = FindPose(graph, move.WalkPoseB);
        if (walkA != null && walkB != null)
        {
            float moveWeight = Math.Clamp(move.CurrentSpeed / MathF.Max(move.WalkSpeed, 0.1f), 0f, 1f);
            PoseMath.BlendPoseIntoWorking(workingBones, walkA, moveWeight * (1f - cycleAlpha));
            PoseMath.BlendPoseIntoWorking(workingBones, walkB, moveWeight * cycleAlpha);
        }

        if (runFactor > 0.01f)
        {
            var runA = FindPose(graph, move.RunPoseA);
            var runB = FindPose(graph, move.RunPoseB);
            if (runA != null && runB != null)
            {
                PoseMath.BlendPoseIntoWorking(workingBones, runA, runFactor * (1f - cycleAlpha));
                PoseMath.BlendPoseIntoWorking(workingBones, runB, runFactor * cycleAlpha);
            }
        }
    }

    private void CommitToSkeleton(List<Entity> bones)
    {
        foreach (var child in bones)
        {
            if (!child.IsAlive() || !child.Has<BoneComponent>() || !child.Has<TransformComponent>())
                continue;

            string boneName = child.Get<BoneComponent>().BoneName;
            if (!_workingBones.TryGetValue(boneName, out var sample))
                continue;

            ref var tr = ref child.Get<TransformComponent>();
            tr.Position = new Vector3D<double>(sample.Position.X, sample.Position.Y, sample.Position.Z);
            Quaternion q = Quaternion.Normalize(sample.Rotation);
            tr.Rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
            tr.Scale = new Vector3(sample.Scale.X, sample.Scale.Y, sample.Scale.Z);

            if (!child.Has<TransformDirtyComponent>())
                AddComponent(child, new TransformDirtyComponent());
        }
    }

    private static PoseDefinition? FindPose(AnimationPoseGraphAsset graph, string name) => graph.Poses.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}


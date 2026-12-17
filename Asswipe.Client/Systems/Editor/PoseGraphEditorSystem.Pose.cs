using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Posing the Pose Graph's characters at the OverlayPose stage. Every node's character holds the guard and, for a move, its
/// strike pose; the stage character plays the timeline. Both go through the same weights AttackAnimationSystem uses
/// (<see cref="AttackAnimationSystem.Weights"/>: windup eases in, the strike lands over the active window, follow-through,
/// then the ease back), with the upper and lower overrides masked to their halves, so what shows here is what the game shows.
/// </summary>
public sealed partial class PoseGraphEditorSystem
{
    private readonly Dictionary<Entity, (CompiledPose Pose, float Weight)> _carry = new();
    private readonly Dictionary<Entity, int> _lastSeg = new();

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose) return;
        Entity rig = ev.RootEntity;
        if (rig == Entity.Null) return;

        if (rig == _stage)
        {
            PlayOnStage(ref ev);
            StandOnLegs(ev);
            return;
        }
        if (!_actorNode.TryGetValue(rig, out int node) || node < 0 || node >= _graph.Nodes.Count) return;

        ApplyGuard(ev);
        var move = _graph.Nodes[node].Move;
        if (move == null) return;
        if (_graph.PoseMode)
        {
            // One pose per node: the node's own pose (and legs), held.
            BlendNode(ev, move, 1f);
            StandOnLegs(ev);
            return;
        }
        // The node's own picture: the strike, held.
        var held = new CombatActionComponent { State = CombatActionState.Active, StateTime = 1f, StateLength = 1f, ChainCount = 1 };
        ApplyMove(ev, move, held);
        StandOnLegs(ev);
    }

    private Dictionary<string, Entity> _standBones = new(StringComparer.Ordinal);  // the shared per-rig map (SkeletonHierarchy.BoneMap): read only

    /// <summary>The legs set the height, as in game (ManeuverAnimationSystem): a guard or move authored with its feet off
    /// the floor is shown standing on them.</summary>
    private void StandOnLegs(in PoseEvaluationEvent ev)
    {
        _standBones = SkeletonHierarchy.BoneMap(ev.RootEntity);
        RigPoseMath.StandOnLegs(ev.RootEntity, ev.WorkingBones, ev.RestPose, _standBones);
    }

    private void PlayOnStage(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        ApplyGuard(ev);
        if (_timeline.Count == 0) return;
        int seg = PoseGraph.SegmentAt(_timeline, _playTime, out float local);
        if (seg < 0) return;
        var s = _timeline[seg];
        if (_graph.PoseMode)
        {
            PosePoseStage(ev, s, local);
            return;
        }

        // A new move taking over (a link, or the loop wrapping round): hold what the body showed and fade it out, as
        // AttackAnimationSystem does between moves.
        if (_lastSeg.TryGetValue(rig, out int last) && last != seg && last >= 0 && last < _timeline.Count)
        {
            var was = _timeline[last];
            bool newMove = s.Phase == PoseGraph.Phase.Windup && (was.Node != s.Node || was.Phase != PoseGraph.Phase.Windup);
            bool wrapped = seg < last;
            if ((newMove && s.Linked) || wrapped)
                _carry[rig] = (_evaluation.CaptureCurrentSnapshot(rig, "posegraph-carry", _attackAnim.TransitionTime), 1f);
        }
        _lastSeg[rig] = seg;

        var move = _graph.Nodes[s.Node].Move;
        if (move != null && s.Phase != PoseGraph.Phase.Hold)
            ApplyMove(ev, move, PoseGraph.ActionOf(s, local, s.Linked ? 2 : 1));

        if (_carry.TryGetValue(rig, out var c))
        {
            float w = c.Weight;
            RigPoseMath.BlendMasked(ev.WorkingBones, c.Pose, w * w * (3f - 2f * w), null);
            float rate = _playing ? Speeds[_speedIndex] : 0f;
            w -= MathF.Max(0f, ev.DeltaTime) * rate / MathF.Max(1e-3f, _attackAnim.TransitionTime);
            if (w <= 0f) _carry.Remove(rig); else _carry[rig] = (c.Pose, w);
        }
    }

    /// <summary>
    /// Pose graph playback, the way AttackAnimationSystem blends it in game: moving into a pose, the pose it comes from at
    /// full weight and the new one over it (a strike eased over the first 75% of the move, so the fist accelerates); a held
    /// pose at full weight; letting go, the strike easing out over the guard (or into a recovery pose).
    /// </summary>
    private void PosePoseStage(in PoseEvaluationEvent ev, in PoseGraph.Segment s, float local)
    {
        float t = s.Length > 1e-4f ? Math.Clamp(local / s.Length, 0f, 1f) : 1f;
        var node = _graph.Nodes[s.Node].Move;
        var from = s.From >= 0 ? _graph.Nodes[s.From].Move : null;
        if (node == null) return;
        switch (s.Phase)
        {
            case PoseGraph.Phase.Windup:
                if (from != null && from.Stage != PoseStage.Guard) BlendNode(ev, from, 1f);
                BlendNode(ev, node, Smooth(t));
                break;
            case PoseGraph.Phase.Active:
                if (from != null && from.Stage != PoseStage.Guard) BlendNode(ev, from, 1f);
                BlendNode(ev, node, Smooth(Math.Clamp(t / 0.75f, 0f, 1f)));
                break;
            case PoseGraph.Phase.Hold:
                if (node.Stage != PoseStage.Guard) BlendNode(ev, node, 1f);
                break;
            case PoseGraph.Phase.Recovery:
                if (from != null && from.Stage != PoseStage.Guard)
                {
                    BlendNode(ev, node, 1f);
                    BlendNode(ev, from, Smooth(t));
                }
                else BlendNode(ev, node, 1f - Smooth(t));
                break;
        }
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    /// <summary>A pose-graph node's pose on the upper body and its legs pose on the legs (as AttackAnimationSystem.BlendNode).</summary>
    private static void BlendNode(in PoseEvaluationEvent ev, AttackDefinition node, float weight)
    {
        if (weight <= 0f) return;
        if (node.Pose.IsValid && ev.Lookup.TryGet(node.Pose, out var top)) RigPoseMath.BlendMasked(ev.WorkingBones, top, weight, node.Legs.IsValid ? (Func<string, bool>)RigPoseMath.IsUpperBody : RigPoseMath.IsUpperBodyAndHips);
        if (node.Legs.IsValid && ev.Lookup.TryGet(node.Legs, out var legs)) RigPoseMath.BlendMasked(ev.WorkingBones, legs, weight, RigPoseMath.IsLegsLayer);
    }

    private static void ApplyGuard(in PoseEvaluationEvent ev)
    {
        if (ev.Lookup.TryGet(GuardPose, out var guard)) RigPoseMath.BlendMasked(ev.WorkingBones, guard, 1f, RigPoseMath.IsUpperBody);
    }

    private static void ApplyMove(in PoseEvaluationEvent ev, AttackDefinition move, in CombatActionComponent a)
    {
        if (move.HasChain)
        {
            float time = AttackChain.ChainTime(move, a.State, a.StateTime);
            AttackChain.Sample(move, time, out int from, out int to, out float w);
            if (to >= 0)
            {
                if (from >= 0) BlendStep(ev, move.Steps[from], 1f);
                BlendStep(ev, move.Steps[to], w);
            }
            else if (from >= 0) BlendStep(ev, move.Steps[from], 1f - w);
            return;
        }
        AttackAnimationSystem.Weights(a, out float windup, out float strike, out float follow);
        ApplyHalf(ev, move.Upper, windup, strike, follow, move.Lower == null ? (Func<string, bool>)RigPoseMath.IsUpperBodyAndHips : RigPoseMath.IsUpperBody);
        ApplyHalf(ev, move.Lower, windup, strike, follow, RigPoseMath.IsLegsLayer);
    }

    private static void ApplyHalf(in PoseEvaluationEvent ev, AttackPoseOverride? half, float windup, float strike, float follow, Func<string, bool> mask)
    {
        if (half == null || half.Weight <= 0f) return;
        if (windup > 0f && half.Windup.IsValid && ev.Lookup.TryGet(half.Windup, out var w))
            RigPoseMath.BlendMasked(ev.WorkingBones, w, windup * half.Weight, mask);
        if (strike > 0f && half.Strike.IsValid && ev.Lookup.TryGet(half.Strike, out var s))
            RigPoseMath.BlendMasked(ev.WorkingBones, s, strike * (1f + half.Overshoot * follow) * half.Weight, mask);
    }

    private static void BlendStep(in PoseEvaluationEvent ev, AttackPoseStep step, float weight)
    {
        if (weight <= 0f) return;
        if (step.Legs.IsValid)
        {
            if (step.Pose.IsValid && ev.Lookup.TryGet(step.Pose, out var top)) RigPoseMath.BlendMasked(ev.WorkingBones, top, weight * step.Weight, RigPoseMath.IsUpperBody);
            if (ev.Lookup.TryGet(step.Legs, out var legs)) RigPoseMath.BlendMasked(ev.WorkingBones, legs, weight * step.Weight, RigPoseMath.IsLegsLayer);
            return;
        }
        Func<string, bool>? mask = step.Body switch
        {
            AttackBody.Upper => RigPoseMath.IsUpperBodyAndHips,
            AttackBody.Lower => RigPoseMath.IsLegsLayer,
            _ => null,
        };
        if (step.Pose.IsValid && ev.Lookup.TryGet(step.Pose, out var pose)) RigPoseMath.BlendMasked(ev.WorkingBones, pose, weight * step.Weight, mask);
    }
}

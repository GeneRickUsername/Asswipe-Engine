using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Spills;

/// <summary>Brings the hand along that draws a tool over a surface.</summary>
public sealed class CleaningPoseSystem : EntitySystem
{
    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<CleaningStrokeComponent>() || !e.Has<FabrikChainSourceComponent>()) return;
        var stroke = e.Get<CleaningStrokeComponent>();
        if (stroke.Weight <= 0f || !HandsSystem.Valid(stroke.Hand) || !stroke.Hand.Has<BoneComponent>() || e.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        string name = stroke.Hand.Get<BoneComponent>().BoneName;
        for (int i = 0; i < chains.Count; i++)
        {
            var chain = chains[i];
            if (chain.EndEffectorBone != name) continue;
            var from = SkeletonHierarchy.ComputeWorldMatrix(stroke.Hand).GetTranslation();
            chain.TargetPosition = from + (stroke.Target - from) * stroke.Weight;
            chain.HasTargetRotation = chain.TargetIsSocket = false;
            chain.Claimed = true;
            chains[i] = chain;
        }
    }
}

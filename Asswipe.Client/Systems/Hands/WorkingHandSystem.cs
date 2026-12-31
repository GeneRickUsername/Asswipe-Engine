using Asswipe.Shared.Systems.Movement;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

/// <summary>Brings the hand to where someone works with it, and back when they stop.</summary>
public sealed class WorkingHandSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -56; // after everything that works with hands

    /// <summary>Seconds for the hand to get to the work or back, and cursor-lag sharpness for the pointer hand.</summary>
    private const float Seconds = 0.2f;
    private const float CursorLagSharpness = 16f;
    /// <summary>The shoulders over the feet, and how close to them the hand comes (m).</summary>
    private const float Shoulders = 1.3f, Closest = 0.35f;

    private static readonly QueryDescription Working = new QueryDescription().WithAll<WorkingHandComponent>();
    private readonly Dictionary<Entity, Vector3D<double>> _smoothedTarget = new();

    /// <summary>Has a hand work at a point for this frame, with a tool that reaches this far (m) out of it.</summary>
    public void Reach(Entity actor, Entity hand, Vector3D<double> point, float tool)
    {
        if (!actor.Has<TransformComponent>() || !HandsSystem.Valid(hand)) return;
        var up = CombatMovementSystem.Above(actor, Shoulders) - point;
        double far = up.Length;
        if (!actor.Has<WorkingHandComponent>()) AddComponent(actor, new WorkingHandComponent());
        ref var working = ref actor.Get<WorkingHandComponent>();
        (working.Hand, working.Wanted) = (hand, true);
        working.Target = far < 1e-3 ? point : point + up * (Math.Clamp(far - Closest, 0.0, tool) / far);
    }

    public override void Update(float deltaTime)
    {
        float alpha = 1f - MathF.Exp(-MathF.Max(0f, deltaTime) * CursorLagSharpness);
        Core.World.Query(in Working, (Entity e, ref WorkingHandComponent working) =>
        {
            working.Weight = Math.Clamp(working.Weight + (working.Wanted ? deltaTime : -deltaTime) / Seconds, 0f, 1f);
            if (working.Weight <= 0f) _smoothedTarget.Remove(e);
            else if (!_smoothedTarget.TryGetValue(e, out var prev)) _smoothedTarget[e] = working.Target;
            else _smoothedTarget[e] = prev + (working.Target - prev) * alpha;
            working.Wanted = false;
        });
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<WorkingHandComponent>() || !e.Has<FabrikChainSourceComponent>()) return;
        var stroke = e.Get<WorkingHandComponent>();
        if (stroke.Weight <= 0f || !HandsSystem.Valid(stroke.Hand) || !stroke.Hand.Has<BoneComponent>() || e.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        var target = _smoothedTarget.TryGetValue(e, out var sm) ? sm : stroke.Target;
        string name = stroke.Hand.Get<BoneComponent>().BoneName;
        for (int i = 0; i < chains.Count; i++)
        {
            var chain = chains[i];
            if (chain.EndEffectorBone != name) continue;
            var from = SkeletonHierarchy.ComputeWorldMatrix(stroke.Hand).GetTranslation();
            chain.TargetPosition = from + (target - from) * stroke.Weight;
            chain.HasTargetRotation = chain.TargetIsSocket = false;
            chain.Claimed = true;
            chains[i] = chain;
        }
    }
}

using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Advances every <see cref="PoseChainPlayerComponent"/> and blends its chain into the rig at the OverlayPose stage, through
/// <see cref="PoseChainMath"/> (the same per-step timing attack chains and maneuver chains use). Main / -58: after
/// gameplay set the frame's chains, before AnimationEvaluationSystem (-50) evaluates the rigs.
/// </summary>
public sealed class PoseChainSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58;

    private readonly QueryDescription _players = new QueryDescription().WithAll<PoseChainPlayerComponent>();

    /// <summary>Last sample per rig (tests, the editor's timeline readout).</summary>
    public readonly Dictionary<Entity, (int From, int To, float Weight, float Time, float Length)> LastSample = new();

    /// <summary>The chain a player plays: its inline chain, or the registered prototype.</summary>
    public PoseChainPrototype? Resolve(in PoseChainPlayerComponent player) =>
        player.Inline ?? (player.Chain.IsValid ? Proto.TryIndex<PoseChainPrototype>(player.Chain.Id!) : null);

    public override void Update(float deltaTime)
    {
        if (LastSample.Count > 256) LastSample.Clear();
        Core.World.Query(in _players, (Entity e, ref PoseChainPlayerComponent p) =>
        {
            if (!p.Playing) return;
            var chain = Resolve(p);
            if (chain == null || chain.Steps.Count == 0) return;
            bool loop = p.Loop || chain.Loop;
            float length = PoseChainMath.Length(chain.Steps, loop ? 0f : chain.Return);
            p.Time += deltaTime * MathF.Max(0f, p.Speed);
            if (!loop && p.Time >= length) { p.Time = length; p.Playing = false; p.Finished = true; }
        });
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose || !ev.RootEntity.Has<PoseChainPlayerComponent>()) return;
        var p = ev.RootEntity.Get<PoseChainPlayerComponent>();
        var chain = Resolve(p);
        if (chain == null || chain.Steps.Count == 0 || p.Weight <= 1e-4f) return;
        if (!p.Playing && p.Finished) return; // played out: the chain has blended back out
        bool loop = p.Loop || chain.Loop;
        PoseChainMath.Sample(chain.Steps, p.Time, chain.Return, loop, p.Reverse, out int from, out int to, out float w);
        PoseChainMath.Apply(ev.Lookup, chain.Steps, from, to, w, ev.WorkingBones, Math.Clamp(p.Weight, 0f, 1f));
        LastSample[ev.RootEntity] = (from, to, w, p.Time, PoseChainMath.Length(chain.Steps, loop ? 0f : chain.Return));
    }
}

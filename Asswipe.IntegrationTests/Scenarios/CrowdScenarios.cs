using System.Collections;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Maps;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// A big fight on a planet: eighteen fighters, half of them dead on the ground. Prints what every system costs, in time
/// and in memory allocated, and checks that the dead are left alone. Every check prints a RESULT line (see
/// <see cref="CrowdTests"/>).
/// </summary>
[Scenario("crowd", Small = true)]
public static class CrowdScenarios
{
    const float Step = 1f / 60f;
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    sealed class Cost { public double Ms, Most; public long Bytes; }

    static readonly ExecutionPhase[] Phases = [ExecutionPhase.PrePhysics, ExecutionPhase.Main, ExecutionPhase.Physics, ExecutionPhase.PostPhysics];

    /// <summary>One logic frame without drawing, each system's time and allocations added to <paramref name="costs"/>.</summary>
    static void Tick(Dictionary<ExecutionPhase, List<IEntitySystem>> systems, Dictionary<string, Cost> costs)
    {
        foreach (var phase in Phases)
            foreach (var system in systems[phase])
            {
                if (system is ScenarioDriverSystem) continue;
                long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                system.Update(Step);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (costs == null) continue;
                string name = system.GetType().Name;
                if (!costs.TryGetValue(name, out var cost)) costs[name] = cost = new Cost();
                cost.Ms += ms;
                cost.Most = Math.Max(cost.Most, ms);
                cost.Bytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
            }
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var ground = Sys<GroundSystem>();
        var planet = ground.Nearest(default, out var frame);
        Report.Check("planet", playing && planet != Entity.Null, sp.LastError ?? "");
        if (!playing || planet == Entity.Null) yield break;
        // The engine holds physics off for its first 10 s; there is nothing to wait for here.
        typeof(Core).GetField("_elapsedTime", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(ScenarioApp.C, 11.0);
        var systems = (Dictionary<ExecutionPhase, List<IEntitySystem>>)typeof(SystemRegistry)
            .GetField("_phaseSystems", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ScenarioApp.C.SystemRegistry)!;

        var middle = sp.PlayerEntity.Get<TransformComponent>().Position;
        var up = Vector3D.Normalize(middle - frame.Middle);
        var east = Vector3D.Normalize(Vector3D.Cross(up, new Vector3D<double>(0.3, 0.2, 1)));
        var north = Vector3D.Cross(east, up);
        var fighters = new List<Entity>();
        for (int i = 0; i < 18; i++)
        {
            double turn = i * Math.Tau / 9, away = i < 9 ? 3 : 6;
            var at = middle + (east * Math.Cos(turn) + north * Math.Sin(turn)) * away;
            var fighter = Sys<MapSystem>().SpawnCharacter("ArmoredFoe", at + up * (0.2 - ground.Over(at)), 0f, false);
            if (i < 9 && fighter.Has<AiComponent>()) fighter.Get<AiComponent>().Team = 10 + i; // everyone against everyone
            fighters.Add(fighter);
        }
        for (int i = 0; i < 10; i++) yield return null;
        var (dead, living) = (fighters.Skip(9).ToList(), fighters.Take(9).ToList());
        foreach (var e in dead) Sys<BodySystem>().Kill(e, "test");
        for (int i = 0; i < 40; i++) { Thread.Sleep(50); Sys<GroundColliderSystem>().Update(0f); } // the ground under them
        int Asleep() => dead.Count(e => e.Get<RagdollComponent>().AtRest);
        for (int i = 0; i < 900 && (i < 300 || Asleep() < dead.Count); i++) Tick(systems, null);
        Report.Check("dead.sleep", Asleep() >= dead.Count - 1, $"{Asleep()} of {dead.Count} asleep");
        foreach (var e in living) if (SkeletonHierarchy.IsAlive(e)) BalanceScenarios.Heal(e);

        var costs = new Dictionary<string, Cost>();
        const int frames = 300;
        int rigs = 0, collections = GC.CollectionCount(0), second = GC.CollectionCount(2);
        var paused = GC.GetTotalPauseDuration();
        for (int i = 0; i < frames; i++) { Tick(systems, costs); rigs += Sys<AnimationEvaluationSystem>().EvaluatedRigs; }
        paused = GC.GetTotalPauseDuration() - paused;
        Report.Info($"{costs.Values.Sum(c => c.Ms) / frames:0.00} ms and {costs.Values.Sum(c => c.Bytes) / frames / 1024} KB a frame, "
            + $"{GC.CollectionCount(0) - collections} collections ({GC.CollectionCount(2) - second} full) paused {paused.TotalMilliseconds / frames:0.00} ms a frame, {(float)rigs / frames:0.0} rigs posed");
        foreach (var (name, c) in costs.OrderByDescending(c => c.Value.Ms).Take(45))
            Report.Info($"{name,-34} {c.Ms / frames,7:0.000} ms  most {c.Most,7:0.00}  {c.Bytes / frames / 1024.0,8:0.0} KB");
        Report.Check("dead.left-alone", rigs <= frames * (living.Count + 1 + dead.Count - Asleep()) + frames, $"{(float)rigs / frames:0.0} rigs posed a frame, {living.Count} living, {Asleep()} asleep");
    }
}

using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Aggressive enemy brains in the Arena, with the brains running (AiSystem active): the armored foe does not let a
/// fighter on the floor off. The player knocked down in front of it gets kicked while it lies there (a beatdown); the bug,
/// its own ally, knocked down next to it gets the same (infighting); and an ally that strikes it becomes its target while
/// still on its feet (a grudge). Every check prints a RESULT line (see <see cref="BeatdownTests"/>).
/// </summary>
public static class BeatdownScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        var brains = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => brains.Add(e));
        Entity foe = brains.FirstOrDefault(e => e.Get<AiComponent>().Beatdown && e.Get<AiComponent>().Infighting);
        Entity ally = brains.FirstOrDefault(e => e != foe && e.Get<AiComponent>().Team == (foe == Entity.Null ? -1 : foe.Get<AiComponent>().Team));
        Report.Check("foes", p != Entity.Null && foe != Entity.Null && ally != Entity.Null, $"{brains.Count} brains, beatdown+infighting foe {foe != Entity.Null}, ally {ally != Entity.Null}");
        if (p == Entity.Null || foe == Entity.Null || ally == Entity.Null) yield break;
        var ai = Sys<AiSystem>();
        var reactions = Sys<HitReactionSystem>();
        Sys<WoundCareSystem>().Enabled = false;

        // The engine holds physics off for its first 10 s: no ragdoll bodies before then. Keep the brains apart meanwhile.
        var start = Pos(p);
        var allyFar = start + new Vector3(0f, 0f, 30f);
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta)
        {
            BalanceScenarios.Place(ally, allyFar, 0f);
            BalanceScenarios.Place(foe, start + new Vector3(0f, 0f, -30f), 0f);
            yield return null;
        }

        // Kicks the foe starts at a target (a new windup aimed at it), while that target lies on the floor.
        int Watch(Entity target, ref CombatActionState last)
        {
            var a = foe.Get<CombatActionComponent>();
            int started = a.State == CombatActionState.Windup && last != CombatActionState.Windup && a.StrikeTarget == target ? 1 : 0;
            last = a.State;
            return started;
        }

        // ------------------------------------------------------------------ the player put down in front of the foe
        // The foe stands 2.5 m off, facing the player, who goes down and is held there (out cold).
        BalanceScenarios.Place(foe, start + new Vector3(2.5f, 0f, 0f), -MathF.PI / 2f);
        for (int i = 0; i < 3; i++) { BalanceScenarios.Place(ally, allyFar, 0f); yield return null; }
        bool down = reactions.KnockDown(p, 0.05f);
        if (down) p.Get<HitReactionComponent>().HeldDown = true;
        Report.Info($"player knocked down {down}");
        int hitsBefore = ai.BeatdownHits.Count;
        int kicks = 0; bool targeted = false; float closest = float.MaxValue;
        var last = CombatActionState.Idle;
        for (float t = 0; t < 7f; t += ScenarioApp.LastDelta)
        {
            BalanceScenarios.Place(ally, allyFar, 0f);
            yield return null;
            if (!CombatActionSystem.IsDown(p)) continue;
            targeted |= foe.Get<AiComponent>().Target == p;
            kicks += Watch(p, ref last);
            closest = MathF.Min(closest, Vector3.Distance(Pos(foe), CombatActionSystem.BodyPosition(p, p.Get<TransformComponent>()).ToFloat()));
        }
        int landed = ai.BeatdownHits.Skip(hitsBefore).Count(h => h.Attacker == foe && h.Target == p);
        Report.Info($"player on the floor: foe targeted it {targeted}, came within {closest:0.00} m, started {kicks} kicks at it, {landed} landed");
        Report.Check("player.targeted", down && targeted, $"knocked down {down}, foe's target {(targeted ? "the player" : "not the player")}");
        Report.Check("player.closes-in", closest < 1.6f, $"closest {closest:0.00} m to the body");
        Report.Check("player.kicked", kicks >= 2, $"{kicks} kicks started at the body on the floor");
        Report.Check("player.lands", landed >= 1, $"{landed} kicks landed on the body on the floor");

        // ------------------------------------------------------------------ an ally put down next to the foe
        // Both far from the player (out of its sight): the ally goes down 2.5 m in front of the foe and is held there.
        var away = start + new Vector3(0f, 0f, 30f);
        BalanceScenarios.Place(foe, away + new Vector3(2.5f, 0f, 0f), -MathF.PI / 2f);
        BalanceScenarios.Place(ally, away, MathF.PI / 2f);
        for (int i = 0; i < 3; i++) yield return null;
        bool allyDown = reactions.KnockDown(ally, 0.05f);
        if (allyDown) ally.Get<HitReactionComponent>().HeldDown = true;
        hitsBefore = ai.BeatdownHits.Count;
        int allyKicks = 0; bool allyTargeted = false;
        last = CombatActionState.Idle;
        for (float t = 0; t < 7f; t += ScenarioApp.LastDelta)
        {
            yield return null;
            if (!CombatActionSystem.IsDown(ally)) continue;
            allyTargeted |= foe.Get<AiComponent>().Target == ally;
            allyKicks += Watch(ally, ref last);
        }
        int allyLanded = ai.BeatdownHits.Skip(hitsBefore).Count(h => h.Attacker == foe && h.Target == ally);
        Report.Info($"ally on the floor: foe targeted it {allyTargeted}, started {allyKicks} kicks at it, {allyLanded} landed");
        Report.Check("ally.targeted", allyDown && allyTargeted, $"knocked down {allyDown}, foe's target {(allyTargeted ? "the ally" : "not the ally")}");
        Report.Check("ally.kicked", allyKicks >= 2, $"{allyKicks} kicks started at the ally on the floor");

        // ------------------------------------------------------------------ an ally that strikes it
        // The ally back on its feet strikes the foe: the foe takes a grudge and goes for it while it stands.
        ally.Get<HitReactionComponent>().HeldDown = false;
        for (float t = 0; t < 12f && (ally.Get<HitReactionComponent>().KnockedDown || CombatActionSystem.IsDown(ally)); t += ScenarioApp.LastDelta) yield return null;
        bool allyUp = !ally.Get<HitReactionComponent>().KnockedDown && !CombatActionSystem.IsDown(ally);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        bool ignoredStanding = foe.Get<AiComponent>().Target != ally;
        ai.Provoke(foe, ally);
        bool grudge = ai.GrudgesTaken.Any(g => g.Victim == foe && g.Attacker == ally);
        bool turned = false;
        for (float t = 0; t < 3f && !turned; t += ScenarioApp.LastDelta)
        {
            yield return null;
            turned = foe.Get<AiComponent>().Target == ally && !CombatActionSystem.IsDown(ally);
        }
        Report.Info($"ally up {allyUp}, foe left it be once up {ignoredStanding}, grudge {grudge}, foe turned on it {turned}");
        Report.Check("ally.spared-when-up", allyUp && ignoredStanding, $"ally up {allyUp}, foe's target the ally {!ignoredStanding}");
        Report.Check("grudge.turns", grudge && turned, $"grudge {grudge}, foe went for the ally standing {turned}");
    }
}

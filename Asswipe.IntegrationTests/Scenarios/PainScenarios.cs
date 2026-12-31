using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Pain, knockouts and oxygen in the Arena: a foe is hurt by a controlled roll (a seed is picked offline so the dice give
/// the wanted result). In pain it can't act and its muscle fades to 80% and it goes down; knocked out it goes into balancing on fading muscle, falls,
/// and stays down until it wakes; low oxygen rolls every 10 s. Every check prints a RESULT line (see <see cref="PainTests"/>).
/// </summary>
[Scenario("pain")]
public static class PainScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    /// <summary>A seed whose first pain roll for <paramref name="damage"/> gives <paramref name="want"/>.</summary>
    static uint SeedFor(float damage, PainOutcome want)
    {
        for (uint seed = 1; seed < 100000; seed++)
        {
            var random = new SharedRandom(seed);
            if (PainRule.Resolve(damage, 1001f * 0.02f, 1001f * 0.01f, ref random).Outcome == want) return seed;
        }
        return 0;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent, NerveComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        var foeSpot = Pos(p) + new Vector3(2.4f, 0, 0);
        void Hold()
        {
            BalanceScenarios.Place(p, spot, MathF.PI / 2f);
            if (foe.Get<RagdollComponent>().Mode == RagdollMode.Animated && !foe.Get<NerveComponent>().Unconscious) BalanceScenarios.Place(foe, foeSpot, -MathF.PI / 2f);
        }
        BalanceScenarios.Heal(foe);
        if (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated) Sys<RagdollSystem>().ExitRagdoll(foe, 0.01f);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) { Hold(); foe.Get<CombatActionComponent>().Intent = default; yield return null; }

        var nerves = Sys<NerveSystem>();
        var reactions = Sys<HitReactionSystem>();

        // ------------------------------------------------------------------ a small blow never rolls
        int rollsBefore = nerves.PainRolls;
        var none = nerves.RollPain(foe, 10f, null);
        Report.Check("small.no-roll", none.Outcome == PainOutcome.None && nerves.PainRolls == rollsBefore && !foe.Get<NerveComponent>().InPain,
            $"outcome {none.Outcome}, rolls {rollsBefore} -> {nerves.PainRolls}");

        // ------------------------------------------------------------------ in pain: slower, and it goes down
        uint seed = SeedFor(30f, PainOutcome.InPain);
        foe.Get<NerveComponent>().Random = new SharedRandom(seed);
        var hurt = nerves.RollPain(foe, 30f, null);
        var n0 = foe.Get<NerveComponent>();
        Report.Check("pain.rolled", hurt.Outcome == PainOutcome.InPain && MathF.Abs(n0.PainLeft - hurt.Seconds) < 0.01f && hurt.Seconds > 0f,
            $"{hurt.Outcome} for {hurt.Seconds:0.0} s, timer {n0.PainLeft:0.0}");
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        var n1 = foe.Get<NerveComponent>();
        Report.Check("pain.slower", n1.InPain && MathF.Abs(n1.MoveScale - 0.8f) < 0.01f && MathF.Abs(n1.LimbSpeedScale - 0.5f) < 0.01f,
            $"move {n1.MoveScale:0.00}, limbs {n1.LimbSpeedScale:0.00}");
        float fade = Math.Clamp(20f - (hurt.Roll - hurt.Line), 2f, 20f);
        float share = foe.Get<RagdollComponent>().Consciousness;
        Report.Check("pain.weakens", MathF.Abs(n1.PainFadeSeconds - fade) < 0.01f && share < 1f && share >= 0.8f,
            $"fade {n1.PainFadeSeconds:0.0} s (want {fade:0.0}), muscle share {share:0.00}");
        foe.Get<NerveComponent>().PainLeft = 60f; // long enough to see it give out
        for (float t = 0; t < fade + 2f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        var down = foe.Get<HitReactionComponent>();
        share = foe.Get<RagdollComponent>().Consciousness;
        Report.Check("pain.goes-down", down.KnockedDown && !down.Stumbling && down.HeldDown && MathF.Abs(share - 0.8f) < 0.01f,
            $"down {down.KnockedDown}, stumbling {down.Stumbling}, held {down.HeldDown}, muscle share {share:0.00}");
        // In pain it can't act: no blow starts and it can't switch hands.
        foe.Get<CombatActionComponent>().Intent = new CombatActionIntent { Attack = true };
        for (int i = 0; i < 3; i++) { Hold(); yield return null; }
        bool refused = !ActRules.CanAct(foe) && foe.Get<CombatActionComponent>().State == CombatActionState.Idle &&
            !Sys<HandsSystem>().SwitchHand(foe);
        Report.Check("pain.cannot-press", !CirculationSystem.CanPressWound(foe), CirculationSystem.WhyCantPress(foe) ?? "can press");
        Report.Check("pain.cannot-act", refused, $"state {foe.Get<CombatActionComponent>().State}");
        // End the pain and let it get up.
        foe.Get<NerveComponent>().PainLeft = 0.2f;
        for (float t = 0; t < 25f && (t < 1f || foe.Get<RagdollComponent>().Mode != RagdollMode.Animated || foe.Get<HitReactionComponent>().KnockedDown); t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        var n2 = foe.Get<NerveComponent>();
        Report.Check("pain.ends", !n2.InPain && ActRules.CanAct(foe) && n2.MoveScale > 0.99f && n2.LimbSpeedScale > 0.99f, $"pain {n2.PainLeft:0.0} s, move {n2.MoveScale:0.00}");

        // ------------------------------------------------------------------ out cold: balances on fading muscle, falls, stays down
        uint koSeed = SeedFor(30f, PainOutcome.Unconscious);
        foe.Get<NerveComponent>().Random = new SharedRandom(koSeed);
        var ko = nerves.RollPain(foe, 30f, null);
        foe.Get<NerveComponent>().UnconsciousLeft = 40f; // long enough to watch it fall; cut short below
        Report.Check("ko.rolled", ko.Outcome == PainOutcome.Unconscious && ko.Penetrated, $"{ko.Outcome} for {ko.Seconds:0.0} s");
        for (float t = 0; t < 0.5f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        Report.Check("ko.cannot-act", !ActRules.CanAct(foe), "out cold");
        var rc = foe.Get<RagdollComponent>();
        var hr = foe.Get<HitReactionComponent>();
        float early = rc.Consciousness;
        Report.Check("ko.arms-do-nothing", foe.Has<ArmGrabStateComponent>() && foe.Get<ArmGrabStateComponent>().Left.Task == ArmTask.None && foe.Get<ArmGrabStateComponent>().Right.Task == ArmTask.None, "arm tasks none while out");
        Report.Check("ko.balances", rc.Mode == RagdollMode.Active && hr.Stumbling && early > 0.6f && early <= 0.8f,
            $"mode {rc.Mode}, stumbling {hr.Stumbling}, muscle share {early:0.00}");
        for (float t = 0; t < 4.5f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        float mid = foe.Get<RagdollComponent>().Consciousness;
        Report.Check("ko.muscle-fades", mid > 0.2f && mid < early - 0.2f, $"muscle share {early:0.00} -> {mid:0.00} after 5 s (ramp 10 s)");
        for (float t = 0; t < 8f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        hr = foe.Get<HitReactionComponent>();
        Report.Check("ko.falls-and-stays", hr.KnockedDown && !hr.Stumbling && hr.HeldDown && foe.Get<NerveComponent>().Unconscious,
            $"down {hr.KnockedDown}, stumbling {hr.Stumbling}, held {hr.HeldDown}");
        for (float t = 0; t < 3f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        Report.Check("ko.stays-down", foe.Get<HitReactionComponent>().KnockedDown && foe.Get<NerveComponent>().Unconscious, "still down 3 s later");
        foe.Get<NerveComponent>().UnconsciousLeft = 0.3f;
        bool up = false;
        for (float t = 0; t < 25f && !up; t += ScenarioApp.LastDelta)
        {
            Hold();
            yield return null;
            up = !foe.Get<HitReactionComponent>().KnockedDown && foe.Get<RagdollComponent>().Mode == RagdollMode.Animated;
        }
        Report.Check("ko.wakes-and-gets-up", up && !foe.Get<NerveComponent>().Unconscious, "up after waking");

        // ------------------------------------------------------------------ low oxygen rolls every 10 s
        BalanceScenarios.Heal(foe);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        float rolledAt = -1f;
        var before = nerves.LastOxygenRoll;
        for (float t = 0; t < 12f; t += ScenarioApp.LastDelta)
        {
            foe.Get<CirculationComponent>().Oxygen = 0.15f;
            Hold();
            yield return null;
            if (rolledAt < 0f && nerves.LastOxygenRoll.Roll != before.Roll) rolledAt = t;
        }
        Report.Check("oxygen.rolls-every-10s", rolledAt > 9f && rolledAt < 11.5f, $"first oxygen roll at {rolledAt:0.0} s (roll {nerves.LastOxygenRoll.Roll:0.#} against {nerves.LastOxygenRoll.Line:0.#})");
        foe.Get<CirculationComponent>().Oxygen = 1f;
        foe.Get<NerveComponent>().UnconsciousLeft = 0f;
        BalanceScenarios.Heal(foe);
    }
}

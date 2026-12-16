using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.Particles;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Blood in the Arena: how much a blunt impact bleeds inside, and blood drops pooling where they land (they go into the
/// puddle and vanish, nothing lingers on the floor). Every check prints a RESULT line (see <see cref="FluidTests"/>).
/// </summary>
public static class FluidScenarios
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
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        var foeSpot = Pos(p) + new Vector3(2.6f, 0, 0);
        var damage = Sys<DamageSystem>();
        var rag = Sys<RagdollSystem>();
        Sys<WoundCareSystem>().Enabled = false;
        void HoldPlayer() => BalanceScenarios.Place(p, spot, MathF.PI / 2f);

        // ------------------------------------------------------------------ internal bleeding from a blunt impact
        // The same hard punch to the chest, once at the old bruise strength (BruiseInternalBleedPerDamage 0.00012) and once as tuned: the blood
        // it drains inside over the next 12 s.
        float defaultScale = foe.Get<CirculationComponent>().BruiseInternalBleedPerDamage;
        float internalLoss = 0f, peakRate = 0f;
        IEnumerator Punch(float scale)
        {
            for (float w = 0; w < 10f && (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated || foe.Get<CombatMovementComponent>().GettingUp); w += ScenarioApp.LastDelta)
            { HoldPlayer(); yield return null; }
            BalanceScenarios.Heal(foe);
            if (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated) rag.ExitRagdoll(foe, 0.01f);
            for (float t = 0; t < 1.2f; t += ScenarioApp.LastDelta)
            {
                HoldPlayer();
                BalanceScenarios.Place(foe, foeSpot, -MathF.PI / 2f);
                foe.Get<CombatActionComponent>().Intent = default;
                yield return null;
            }
            foe.Get<CirculationComponent>().BruiseInternalBleedPerDamage = scale;
            damage.Strike(foe, "chest", new DamageInput { Type = DamageType.Blunt, MassKg = 6f, VelocityMps = 9f, Sharpness = 0f, BaseDamage = 20f, IsMelee = true, IgnoreGuard = true },
                new Vector3(1, 0, 0), out _, p);
            internalLoss = 0f; peakRate = 0f;
            for (float t = 0; t < 12f; t += ScenarioApp.LastDelta)
            {
                HoldPlayer();
                yield return null;
                var c = foe.Get<CirculationComponent>();
                internalLoss += c.InternalBleeding * ScenarioApp.LastDelta;
                peakRate = MathF.Max(peakRate, c.InternalBleeding);
            }
        }

        var r = Punch(0.00012f); while (r.MoveNext()) yield return null;
        float oldLoss = internalLoss, oldPeak = peakRate;
        r = Punch(defaultScale); while (r.MoveNext()) yield return null;
        float newLoss = internalLoss, newPeak = peakRate;
        foe.Get<CirculationComponent>().BruiseInternalBleedPerDamage = defaultScale;
        Report.Info($"internal bleeding: old {oldLoss * 1000f:0} ml (peak {oldPeak * 1000f:0.0} ml/s) -> now {newLoss * 1000f:0} ml (peak {newPeak * 1000f:0.0} ml/s), bruise rate {defaultScale * 1e6f:0} ul/s per damage");
        Report.Check("internal.bleeds", oldLoss > 0.001f, $"old {oldLoss * 1000f:0} ml");
        Report.Check("internal.turned-down", newLoss <= oldLoss * 0.5f, $"{newLoss * 1000f:0} ml vs {oldLoss * 1000f:0} ml before");
        Report.Check("internal.small", newLoss < 0.1f, $"{newLoss * 1000f:0} ml from one hard punch");

        // ------------------------------------------------------------------ blood drops pool and vanish on landing
        var particles = Sys<ParticleSystem>();
        var puddles = Sys<PuddleSystem>();
        particles.Clear();
        particles.Pooling = true;
        bool onHit = particles.BloodOnHit;
        particles.BloodOnHit = false;
        int pooled0 = particles.DropsPooled;
        float litres0 = puddles.LitresPooled;
        var from = spot + new Vector3(0.8f, 1.4f, -0.4f);
        particles.EmitBlood(from, new Vector3(0.3f, 0.4f, 0.2f), 12f, 2.5f, 0.06f);
        yield return null;
        int emitted = particles.BloodInFlight;
        int maxLanded = 0;
        float landTime = 0f;
        for (; landTime < 5f; landTime += ScenarioApp.LastDelta)
        {
            HoldPlayer();
            yield return null;
            maxLanded = Math.Max(maxLanded, particles.Landed);
            if (particles.BloodInFlight == 0) break;
        }
        // A little longer: anything that settled would still be showing.
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; maxLanded = Math.Max(maxLanded, particles.Landed); }
        int pooled = particles.DropsPooled - pooled0;
        float litres = puddles.LitresPooled - litres0;
        Report.Info($"drops: {emitted} emitted, {pooled} pooled ({litres * 1000f:0} ml) in {landTime:0.00} s, {particles.BloodInFlight} still in flight, at most {maxLanded} left on the floor");
        Report.Check("drops.emitted", emitted > 0, $"{emitted}");
        Report.Check("drops.pool", pooled > 0 && litres > 0.03f, $"{pooled} of {emitted} drops, {litres * 1000f:0} ml");
        Report.Check("drops.vanish", maxLanded == 0 && particles.BloodInFlight == 0, $"{maxLanded} lingering, {particles.BloodInFlight} in flight");
        particles.BloodOnHit = onHit;
    }
}

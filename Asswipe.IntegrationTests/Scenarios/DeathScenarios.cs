using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Death and the body that makes it, in the Arena: the one rule (the brain at 0% kills, nothing else does directly), oxygen
/// delivery (diluted blood suffocates) and organ starvation, pain shock on organ efficiency, overpressure from an overfilled
/// bloodstream, the stomach and the liver, limbs drawing oxygen from the blood, and the ghost camera of a dead player. Every
/// check prints a RESULT line (see <see cref="DeathTests"/>).
/// </summary>
public static class DeathScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    static Entity Organ(Entity rig, OrganKind kind)
    {
        Sys<BodySystem>().TryGetOrgan(rig, kind, out var organ);
        return organ;
    }

    static float Health(Entity rig, OrganKind kind) => Organ(rig, kind).Get<OrganComponent>().Health;

    static bool Dead(Entity e) => e.Has<DeadComponent>();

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
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent, CirculationComponent, NerveComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        for (int i = 0; i < 30 && !foe.Get<CirculationComponent>().Initialized; i++) yield return null;

        var body = Sys<BodySystem>();
        var fluids = Sys<FluidSystem>();
        var circulation = Sys<CirculationSystem>();
        var stream = fluids.Container(foe, FluidContainersComponent.Bloodstream)!;
        var stomachBox = fluids.Container(foe, FluidContainersComponent.Stomach)!;
        float maxBrain = Health(foe, OrganKind.Brain);

        // ------------------------------------------------------------------ the one rule: the brain at 0% kills
        BalanceScenarios.Heal(foe);
        for (int i = 0; i < 5; i++) yield return null;
        Report.Check("brain.alive", !Dead(foe), "a healthy body is alive");
        var brain = Organ(foe, OrganKind.Brain);
        brain.Get<OrganComponent>().Health = 0f;
        foreach (var w in Wait(0.6f)) yield return w;
        Report.Check("brain.zero-kills", Dead(foe) && foe.Get<DeadComponent>().Cause == "brain destroyed", Dead(foe) ? $"dead: {foe.Get<DeadComponent>().Cause}" : "not dead");
        foreach (var w in Wait(2f)) yield return w;
        Report.Check("brain.permanent", Dead(foe) && Health(foe, OrganKind.Brain) <= 0f, $"brain {Health(foe, OrganKind.Brain):0.0}");
        BalanceScenarios.Heal(foe);
        for (int i = 0; i < 5; i++) yield return null;
        Report.Check("brain.restore-revives", !Dead(foe) && Health(foe, OrganKind.Brain) >= maxBrain - 0.01f, "respawn heals the brain and clears the death");

        // ------------------------------------------------------------------ nothing else kills directly
        Organ(foe, OrganKind.Heart).Get<OrganComponent>().Health = 0f;
        ref var circ = ref foe.Get<CirculationComponent>();
        circ.Blood = circ.MaxBlood * 0.3f;
        foreach (var w in Wait(2f)) yield return w;
        float oxygen = foe.Get<CirculationComponent>().Oxygen;
        Report.Check("death.no-direct-cause", !Dead(foe) && oxygen < 0.8f, $"heart stopped, blood at 30%: dead {Dead(foe)}, oxygen {oxygen:0.00}");

        // ------------------------------------------------------------------ nothing bleeds when the blood is gone
        BalanceScenarios.Heal(foe);
        {
            ref var empty = ref foe.Get<CirculationComponent>();
            empty.Bleeds = new List<Bleed> { new Bleed { Id = 900, Rate = 0.05f, Bone = "chest", Arterial = true } };
            empty.Bleeding = 0.05f;
            empty.InternalBleeding = 0.01f;
            empty.Blood = 0f;
        }
        foreach (var w in Wait(0.5f)) yield return w;
        var drained = foe.Get<CirculationComponent>();
        Report.Check("bleeding.stops-with-no-blood", drained.Bleeding == 0f && (drained.Bleeds == null || drained.Bleeds.Count == 0) && drained.InternalBleeding == 0f && drained.Blood == 0f,
            $"blood {drained.Blood:0.000} L, bleeding {drained.Bleeding * 1000f:0.0} mL/s, {drained.Bleeds?.Count ?? 0} open wounds");

        // ------------------------------------------------------------------ organs starve, and the brain's end is the death
        BalanceScenarios.Heal(foe);
        foe.Get<CirculationComponent>().StarveRate = 60f; // a short test: the real rate is ~1 point per second
        Organ(foe, OrganKind.Heart).Get<OrganComponent>().Health = 0f;
        float t0 = 0f; bool died = false;
        for (float t = 0; t < 30f && !died; t += ScenarioApp.LastDelta) { yield return null; t0 = t; died = Dead(foe); }
        string cause = died ? foe.Get<DeadComponent>().Cause : "";
        Report.Check("starvation.kills-through-the-brain", died && cause == "oxygen starvation" && Health(foe, OrganKind.Brain) <= 0f, $"dead {died} after {t0:0.0} s: '{cause}', brain {Health(foe, OrganKind.Brain):0.0}");
        foe.Get<CirculationComponent>().StarveRate = new CirculationComponent().StarveRate;
        BalanceScenarios.Heal(foe);
        for (int i = 0; i < 5; i++) yield return null;

        // ------------------------------------------------------------------ oxygen is the share of the bloodstream that is oxygenated blood
        float purity0 = circulation.Purity(foe);
        stream.Add(FluidContainersComponent.Water, 3f);
        foreach (var w in Wait(1.5f)) yield return w;
        float diluted = circulation.Purity(foe), oxygenDiluted = foe.Get<CirculationComponent>().Oxygen;
        Report.Check("oxygen.dilution-suffocates", purity0 > 0.99f && diluted < 0.75f && oxygenDiluted < 0.8f, $"purity {purity0:0.00} -> {diluted:0.00}, oxygen {oxygenDiluted:0.00} with 3 L of water pumped in");
        stream.Add(FluidContainersComponent.Water, -3f);
        foreach (var w in Wait(1.5f)) yield return w;
        Report.Check("oxygen.recovers", foe.Get<CirculationComponent>().Oxygen > 0.95f, $"oxygen {foe.Get<CirculationComponent>().Oxygen:0.00} once the water is gone");
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ pain shock lowers organ efficiency (not integrity)
        float heartFunction = body.Function(foe, OrganKind.Heart);
        foe.Get<NerveComponent>().PainLeft = 20f;
        for (int i = 0; i < 4; i++) yield return null;
        float shocked = body.Efficiency(foe, OrganKind.Heart), shock = foe.Get<NerveComponent>().Shock;
        Report.Check("shock.cuts-efficiency", shock > 0.2f && shocked < heartFunction - 0.05f && MathF.Abs(body.Function(foe, OrganKind.Heart) - heartFunction) < 1e-4f,
            $"shock {shock:0.00}: heart efficiency {heartFunction:0.00} -> {shocked:0.00}, integrity untouched");
        foe.Get<NerveComponent>().PainLeft = 0f;
        for (int i = 0; i < 4; i++) yield return null;
        Report.Check("shock.ends-with-pain", foe.Get<NerveComponent>().Shock == 0f && MathF.Abs(body.Efficiency(foe, OrganKind.Heart) - heartFunction) < 1e-4f, "back to full");
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ overpressure: a little is fine, a litre or two is not
        float OrganSum() => Health(foe, OrganKind.Liver) + Health(foe, OrganKind.Heart) + Health(foe, OrganKind.Brain) + Health(foe, OrganKind.Stomach);
        float before = OrganSum();
        fluids.Tick(foe, 1f);
        stream.Add(FluidContainersComponent.Water, stream.Capacity + 0.2f - stream.Volume);
        for (int i = 0; i < 5; i++) fluids.Tick(foe, 1f);
        float small = foe.Get<BloodstreamComponent>().Overfill;
        Report.Check("overpressure.little-is-fine", small > 0.15f && MathF.Abs(OrganSum() - before) < 1e-3f, $"{small:0.00} L over, organ health {before:0.0} -> {OrganSum():0.0}");
        stream.Add(FluidContainersComponent.Water, 1.6f);
        bool limbs = foe.Has<LimbConditionComponent>();
        float limbBefore = limbs ? foe.Get<LimbConditionComponent>().ArmL : 0f;
        for (int i = 0; i < 4; i++) fluids.Tick(foe, 1f);
        float big = foe.Get<BloodstreamComponent>().Overfill;
        Report.Check("overpressure.litres-hurt-organs", big > 1.5f && OrganSum() < before - 1f && Health(foe, OrganKind.Liver) < 50f, $"{big:0.00} L over, organ health {before:0.0} -> {OrganSum():0.0}");
        Report.Check("overpressure.hurts-limbs", !limbs || foe.Get<LimbConditionComponent>().ArmL > limbBefore + 1f, limbs ? $"arm damage {limbBefore:0.0} -> {foe.Get<LimbConditionComponent>().ArmL:0.0}" : "no limbs component");
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ the stomach digests and pumps; the acid stays
        stomachBox.Contents.Clear();
        stomachBox.Add("Protein", 0.4f); stomachBox.Add(FluidContainersComponent.Water, 0.3f); stomachBox.Add("HydrochloricAcid", 0.05f);
        ref var stomach = ref foe.Get<StomachComponent>();
        stomach.DigestRate = 0.5f; stomach.PumpRate = 0.5f;
        float food0 = stream.Get(FluidContainersComponent.Nutrients);
        for (int i = 0; i < 6; i++) fluids.Tick(foe, 1f);
        float acidInStomach = stomachBox.Get("HydrochloricAcid") + stomachBox.Get("GastricAcid"), acidInBlood = stream.Get("HydrochloricAcid") + stream.Get("GastricAcid");
        Report.Check("stomach.digests-into-nutrients", stomachBox.Get("Protein") < 0.1f && stream.Get(FluidContainersComponent.Nutrients) > food0 + 0.05f,
            $"protein {0.4f:0.00} -> {stomachBox.Get("Protein"):0.00} L in the stomach, blood nutrients {food0:0.000} -> {stream.Get(FluidContainersComponent.Nutrients):0.000} L");
        Report.Check("stomach.keeps-the-acid-inside", acidInStomach > 0.04f && acidInBlood < 1e-5f, $"acid in the stomach {acidInStomach:0.000} L, in the blood {acidInBlood:0.000} L");
        Organ(foe, OrganKind.Stomach).Get<OrganComponent>().Health = 0f;
        stomachBox.Contents.Remove(FluidContainersComponent.Nutrients);
        stomachBox.Add("Protein", 0.3f);
        for (int i = 0; i < 3; i++) fluids.Tick(foe, 1f);
        // (a torn stomach also leaks what it holds into the blood, so only the digestion is checked)
        Report.Check("stomach.destroyed-does-nothing", stomachBox.Get(FluidContainersComponent.Nutrients) < 1e-4f, $"nutrients made in the stomach {stomachBox.Get(FluidContainersComponent.Nutrients):0.0000} L");
        foe.Get<StomachComponent>().DigestRate = new StomachComponent().DigestRate;
        foe.Get<StomachComponent>().PumpRate = new StomachComponent().PumpRate;
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ the liver filters toxins out of the blood and spills them
        var liverSystem = Sys<LiverSystem>();
        var spills = Sys<FluidSpillSystem>();
        foe.Get<LiverComponent>().FilterRate = 0.5f;
        stream.Add("HydrochloricAcid", 0.1f);
        float filtered0 = liverSystem.Filtered; int spills0 = spills.Spills;
        for (int i = 0; i < 4; i++) fluids.Tick(foe, 1f);
        Report.Check("liver.filters-and-spills", liverSystem.Filtered > filtered0 + 0.01f && spills.Spills > spills0 && spills.LastFluid is "HydrochloricAcid" or "GastricAcid",
            $"filtered {(liverSystem.Filtered - filtered0) * 1000f:0.0} ml, spills {spills0} -> {spills.Spills} ({spills.LastFluid})");
        Organ(foe, OrganKind.Liver).Get<OrganComponent>().Health = 0f;
        stream.Add("HydrochloricAcid", 0.1f);
        float filtered1 = liverSystem.Filtered;
        for (int i = 0; i < 3; i++) fluids.Tick(foe, 1f);
        Report.Check("liver.destroyed-filters-nothing", MathF.Abs(liverSystem.Filtered - filtered1) < 1e-6f, "a dead liver leaves the toxins in the blood");
        foe.Get<LiverComponent>().FilterRate = new LiverComponent().FilterRate;
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ limbs draw oxygen from the blood: stamina
        for (int i = 0; i < 4; i++) yield return null;
        bool hasLimbs = foe.Has<LimbConditionComponent>();
        Report.Check("limbs.component", hasLimbs, "every fighter has limbs that run on oxygen");
        if (hasLimbs)
        {
            foe.Get<CirculationComponent>().Saturation = 1f;
            LimbConditionSystem.Spend(foe, 0.2f);
            Report.Check("limbs.attack-costs-linear", MathF.Abs(foe.Get<CirculationComponent>().Saturation - 0.8f) < 1e-3f, $"one attack: saturation {foe.Get<CirculationComponent>().Saturation:0.000}");
            float rest = foe.Get<LimbConditionComponent>().Availability;
            for (int i = 0; i < 14; i++)
            {
                LimbConditionSystem.Spend(foe, 0.2f); // mashing M1
                foreach (var w in Wait(0.35f)) yield return w;
            }
            var limbState = foe.Get<LimbConditionComponent>();
            var nerve = foe.Get<NerveComponent>();
            Report.Check("limbs.mashing-winds-them", limbState.Availability < 0.4f && nerve.LimbSpeedScale < 0.5f && nerve.MoveScale < 0.5f,
                $"availability {rest:0.00} -> {limbState.Availability:0.00}, limb speed x{nerve.LimbSpeedScale:0.00}, move x{nerve.MoveScale:0.00}, oxygen {foe.Get<CirculationComponent>().Oxygen:0.00}");
            Report.Check("limbs.organs-served-first", Health(foe, OrganKind.Brain) >= maxBrain - 0.01f && !Dead(foe), $"brain {Health(foe, OrganKind.Brain):0.0}: exertion alone does not starve the organs");
            foreach (var w in Wait(14f)) yield return w;
            Report.Check("limbs.rest-recovers", foe.Get<LimbConditionComponent>().Availability > 0.9f, $"availability {foe.Get<LimbConditionComponent>().Availability:0.00} after resting");
        }
        BalanceScenarios.Heal(foe);

        // ------------------------------------------------------------------ the dead player's camera is a ghost
        var ghost = Sys<GhostCameraSystem>();
        Report.Check("ghost.off-while-alive", !ghost.Active, "the player is alive");
        body.Kill(p, "test");
        for (int i = 0; i < 6; i++) yield return null;
        Report.Check("ghost.on-when-dead", ghost.Active && Dead(p), $"ghost {ghost.Active}");
        body.Restore(p);
        Sys<Asswipe.Client.Systems.Combat.HitReactionSystem>().Revive(p);
        for (int i = 0; i < 6; i++) yield return null;
        Report.Check("ghost.off-after-revive", !ghost.Active && !Dead(p), $"ghost {ghost.Active}");
    }
}

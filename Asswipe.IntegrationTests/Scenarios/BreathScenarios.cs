using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Pipes;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Has the player breathe in the Station map: good air, stale air and none.</summary>
[Scenario("breath")]
public static class BreathScenarios
{
    static Entity Find(QueryDescription query, Func<Entity, bool> fits)
    {
        Entity found = Entity.Null;
        ScenarioApp.C.World.Query(in query, (Entity e) => { if (found == Entity.Null && fits(e)) found = e; });
        return found;
    }

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var station = Find(new QueryDescription().WithAll<AirMapComponent>(), _ => true);
        var player = Find(new QueryDescription().WithAll<CombatMovementComponent, BreathingComponent, TransformComponent>(), e => e.Get<CombatMovementComponent>().PlayerControlled);
        Report.Check("load", playing && station != Entity.Null && player != Entity.Null, sp.LastError ?? "");
        if (station == Entity.Null || player == Entity.Null) yield break;

        var map = station.Get<AirMapComponent>().Map;
        double Litres(string gas) => map.Zones.Sum(z => z.Gas[gas]);
        double oxygen = Litres("Oxygen");
        foreach (var _ in Wait(1.5f)) yield return null;
        var b = player.Get<BreathingComponent>();
        Report.Check("good-air", b.Share > 0.99f && player.Get<CirculationComponent>().Oxygen > 0.95f, $"share {b.Share:0.00}, oxygen {player.Get<CirculationComponent>().Oxygen:0.00}");
        double used = oxygen - Litres("Oxygen"), made = Litres("CarbonDioxide");
        Report.Check("room", used > 0.04 && Math.Abs(made - used * 0.85) < 0.001, $"{used:0.000} L of oxygen used, {made:0.000} L of carbon dioxide made");

        // A tenth of the air is carbon dioxide: 10 kPa.
        foreach (var zone in map.Zones) zone.Gas.Add("CarbonDioxide", zone.Gas.Take(0.1).Total);
        foreach (var _ in Wait(1.5f)) yield return null;
        float dissolved = ScenarioApp.Sys<FluidSystem>().Container(player, FluidContainersComponent.Bloodstream)?.Get("CarbonDioxide") ?? 0f;
        Report.Check("stale", dissolved > 0.04f, $"{dissolved:0.000} L of carbon dioxide in the blood");

        // No air at all. Once that is noticed, from nearly empty blood so it doesn't take long.
        foreach (var zone in map.Zones) zone.Gas.Take(1.0);
        foreach (var _ in Wait(1.2f)) yield return null;
        player.Get<CirculationComponent>().Saturation = 0.22f;
        foreach (var _ in Wait(1.5f)) yield return null;
        b = player.Get<BreathingComponent>();
        var c = player.Get<CirculationComponent>();
        Report.Check("no-air", b is { Share: 0f, AirShare: 0f } && c.Oxygen < c.OxygenLine, $"share {b.Share:0.00}, oxygen {c.Oxygen:0.00}");

        // The same emptiness with a mask, then a full suit, then a torn one.
        float Limbs() { var l = player.Get<LimbConditionComponent>(); return l.ArmL + l.ArmR + l.LegL + l.LegR; }
        float Lungs() => player.Get<BodyComponent>().OrganEntities!.Where(o => o.Has<LungComponent>()).Sum(o => o.Get<OrganComponent>().Health);
        var armor = ScenarioApp.Sys<ArmorPieceSystem>();
        var bodies = ScenarioApp.Sys<BodySystem>();
        Report.Check("burst", Lungs() < 72f && Limbs() > 2f, $"lungs {Lungs():0.0} of 90, limbs hurt {Limbs():0.0}");
        bodies.Restore(player);
        ScenarioApp.Sys<LimbConditionSystem>().Restore(player);
        var mask = armor.Equip(player, "OxygenMask");
        foreach (var _ in Wait(3.5f)) yield return null;
        b = player.Get<BreathingComponent>();
        float holds = mask.Get<AirTankComponent>().Litres;
        Report.Check("mask", Lungs() > 89.9f && Limbs() > 4f && b.AirShare > 0.99f && holds < 200f && holds > 195f,
            $"lungs {Lungs():0.0}, limbs hurt {Limbs():0.0}, air {b.AirShare:0.00}, {holds:0.00} L left");
        armor.StripAll(player);
        ScenarioApp.Sys<LimbConditionSystem>().Restore(player);
        foreach (string id in new[] { "PressureHelmet", "PressureSuit", "PressureGloveLeft", "PressureGloveRight", "PressureBootLeft", "PressureBootRight" }) armor.Equip(player, id);
        foreach (var _ in Wait(2.5f)) yield return null;
        // What pressure alone does: a body that passes out also bruises its limbs in the fall.
        float Hurting() => player.Get<PressureLimitsComponent>().Hurting;
        string Hit() => $"last blow {ScenarioApp.Sys<LimbConditionSystem>().LastLimbHit}, awake {!player.Get<NerveComponent>().Unconscious}, on its feet {!player.Get<HitReactionComponent>().KnockedDown}";
        Report.Check("suit", Lungs() > 89.9f && Hurting() == 0f, $"lungs {Lungs():0.0}, {Hurting():0.00} damage a second, limbs hurt {Limbs():0.0}, {Hit()}");
        var torn = WornGear.Tear(ScenarioApp.C.World, player, "forearm.L", 20f);
        foreach (var _ in Wait(2.5f)) yield return null;
        var hurt = player.Get<LimbConditionComponent>();
        Report.Check("torn", torn.Count == 1 && hurt.ArmL > 0.5f && MathF.Abs(Hurting() - player.Get<PressureLimitsComponent>().Damage) < 0.02f,
            $"{torn.Count} torn, {Hurting():0.00} damage a second, left arm {hurt.ArmL:0.0}, right {hurt.ArmR:0.0}, legs {hurt.LegL:0.0} {hurt.LegR:0.0}, {Hit()}");
        armor.StripAll(player);

        // The oxygen tank in the same room, behind a valve.
        var pipes = station.Get<PipeMapComponent>().Map;
        var tank = station.Get<PipeGridComponent>().Grid.At(new BlockCell(1, 3, 4), SubstanceState.Gas);
        double before = pipes.NetOf(tank)?["Oxygen"] ?? 0, inRooms = Litres("Oxygen");
        bool switched = ScenarioApp.Sys<PipeSystem>().Switch(station, new BlockCell(2, 3, 4), SubstanceState.Gas, true);
        foreach (var _ in Wait(0.7f)) yield return null;
        double left = pipes.NetOf(tank)?["Oxygen"] ?? 0;
        Report.Check("pipes", switched && pipes.Nets.Count == 4 && ScenarioApp.Sys<PipeViewSystem>().DrawnCount == 1 && before > 4000 && left < before - 200 && Litres("Oxygen") > inRooms + 150,
            $"{pipes.Nets.Count} nets, tank {before:0} L -> {left:0} L, rooms {inRooms:0} L -> {Litres("Oxygen"):0} L");
        sp.Leave();
    }
}

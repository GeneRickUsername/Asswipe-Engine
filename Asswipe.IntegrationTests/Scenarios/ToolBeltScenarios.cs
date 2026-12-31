using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Belts by the click: on the band the belt comes off with what is on it, on an item that item, and with a tool in hand it
/// goes in the loop that was clicked. What is on a belt shows wherever the belt is.
/// </summary>
[Scenario("tool-belt")]
public static class ToolBeltScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var game = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = game.PlayOnGround("Arena");
        Report.Check("arena", playing, game.LastError ?? "");
        if (!playing) yield break;
        // The kit goes on once the rig's skeleton is up.
        for (int i = 0; i < 120 && ScenarioApp.Sys<InventorySystem>().AppliedTo(game.PlayerEntity) == null; i++) yield return null;
        yield return null;

        var player = game.PlayerEntity;
        var inventory = ScenarioApp.Sys<InventorySystem>();
        var armor = ScenarioApp.Sys<ArmorPieceSystem>();
        var clicks = ScenarioApp.Sys<AltClickSystem>();
        var hands = ScenarioApp.Sys<HandsSystem>();
        var hand = HandsSystem.Active(player);
        var belt = inventory.AppliedTo(player)!.PiecesBySocket["Waist"];

        IEnumerator Wait()
        {
            for (int i = 0; i < 240 && HandReachSystem.Busy(player); i++) yield return null;
            yield return null;
        }
        // Clicks come level from outside the belt, square on what they are meant for.
        string Click(Entity piece, Vector3D<double> at)
        {
            armor.TryWornPose(in piece.Get<ArmorPieceComponent>(), out var middle, out _);
            var way = (at - middle).ToFloat() with { Y = 0f };
            way = Vector3.Normalize(way);
            return clicks.Resolve(player, at + (way * 2f).ToDouble(), -way, true);
        }
        Vector3D<double> Band(Entity piece, string name)
        {
            var worn = piece.Get<ArmorPieceComponent>();
            armor.TryWornPose(in worn, out var at, out var turn);
            ArmorPieceSystem.PanelWorld(worn.Panels.First(p => p.Name == name), at, turn, worn.WornScale, out var centre, out _, out _);
            return centre;
        }
        string Lie(Entity item)
        {
            item.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0.6, 0, 0);
            return clicks.Resolve(player, item.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        }
        bool Near(Entity item, Vector3D<double> at) => (SkeletonHierarchy.ComputeWorldMatrix(item).GetTranslation() - at).Length < 0.05;

        var scabbard = belt.Get<ContainerComponent>().Slots[0];
        var sword = scabbard.Item;
        string said;

        // On the band: the belt, sword and all.
        said = Click(belt, Band(belt, "Back"));
        for (var w = Wait(); w.MoveNext();) yield return null;
        bool off = SkeletonHierarchy.IsAlive(sword) && HandsSystem.Held(hand) == belt && scabbard.Item == sword && belt.Get<ArmorPieceComponent>().Wearer == Entity.Null;
        Report.Check("belt.band", off, said);
        if (!off) yield break;
        var drawn = ScenarioApp.Sys<WeaponPlacementSystem>().Drawn(sword, 0);
        inventory.TrySlotWorld(belt, 0, out var sheath, out _);
        bool shown = drawn.Count > 0 && drawn[0].Get<TransformComponent>().Scale != Vector3.Zero &&
            (drawn[0].Get<TransformComponent>().Position - sheath).Length < 1.0 &&
            (sheath - SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation()).Length < 0.5;
        Report.Check("belt.carried", shown, $"{drawn.Count} drawn, scabbard {sheath}");
        hands.LetGo(player, belt);
        belt.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 30);

        // A filled toolbelt on the floor.
        var tools = clicks.Proto.SpawnFromPrototype("FullToolBelt");
        tools.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0.6, 0, 0);
        for (int i = 0; i < 3; i++) yield return null;
        var slots = tools.Get<ContainerComponent>().Slots;
        var held = slots.Where(s => SkeletonHierarchy.IsAlive(s.Item)).ToList();
        int asked = tools.Get<PopulateContainerComponent>().Items.Count;
        Report.Check("toolbelt.filled", asked == 11 && held.Count == asked && slots.Count > asked, $"{held.Count} of {asked} tools in {slots.Count} loops");
        double floor = tools.Get<TransformComponent>().Position.Y;
        bool lying = held.All(s =>
        {
            var at = s.Item.Get<TransformComponent>();
            return at.Position.Y > floor && at.Position.Y < floor + 0.1 && Math.Abs(Vector3.Transform(Vector3.UnitZ, at.Rotation).Y) < 0.01f &&
                (at.Position - tools.Get<TransformComponent>().Position).Length < 0.5;
        });
        Report.Check("toolbelt.floor", lying, "tools lie flat round the belt");

        // Picked up and put on.
        said = Lie(tools);
        for (var w = Wait(); w.MoveNext();) yield return null;
        ScenarioApp.Sys<WearSystem>().WearPoint(player, tools, out var waist);
        said += " | " + clicks.Resolve(player, waist + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        for (var w = Wait(); w.MoveNext();) yield return null;
        yield return null;
        bool worn = tools.Get<ArmorPieceComponent>().Wearer == player;
        bool hang = worn && held.All(s => inventory.TrySlotWorld(tools, slots.IndexOf(s), out var at, out _) && Near(s.Item, at));
        foreach (var slot in slots)
        {
            var down = Vector3.Transform(Vector3.UnitZ, slot.Rotation);
            var flat = Vector3.Transform(Vector3.UnitX, slot.Rotation);
            hang &= down.Y < -0.99f && Vector3.Dot(flat, Vector3.Normalize(slot.Position with { Y = 0f })) is > 0.7f or < -0.7f;
        }
        Report.Check("toolbelt.worn", hang, said);
        if (!worn) yield break;

        // Off with one tool, and into a loop on the other side.
        var from = held[0];
        var tool = from.Item;
        inventory.TrySlotWorld(tools, slots.IndexOf(from), out var place, out _);
        said = Click(tools, place);
        for (var w = Wait(); w.MoveNext();) yield return null;
        bool took = HandsSystem.Held(hand) == tool && !SkeletonHierarchy.IsAlive(from.Item) && tools.Get<ArmorPieceComponent>().Wearer == player;
        Report.Check("toolbelt.take", took, said);
        var into = slots.Last(s => !SkeletonHierarchy.IsAlive(s.Item));
        inventory.TrySlotWorld(tools, slots.IndexOf(into), out place, out _);
        said = Click(tools, place);
        for (var w = Wait(); w.MoveNext();) yield return null;
        Report.Check("toolbelt.loop", took && into.Item == tool && !SkeletonHierarchy.IsAlive(from.Item) && Near(tool, place), $"wanted {into.Name}, {said}");

        // The sword belt goes back on with the sword still in it, and the sword is the wearer's again.
        Click(tools, Band(tools, "Front"));
        for (var w = Wait(); w.MoveNext();) yield return null;
        bool full = HandsSystem.Held(hand) == tools && held.Count(s => SkeletonHierarchy.IsAlive(s.Item)) == asked - 1;
        hands.LetGo(player, tools);
        tools.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 30);
        Lie(belt);
        for (var w = Wait(); w.MoveNext();) yield return null;
        ScenarioApp.Sys<WearSystem>().WearPoint(player, belt, out waist);
        said = clicks.Resolve(player, waist + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        for (var w = Wait(); w.MoveNext();) yield return null;
        Report.Check("belt.back", full && belt.Get<ArmorPieceComponent>().Wearer == player && scabbard.Item == sword && new WeaponView(player).IndexOf("Sword") >= 0,
            $"toolbelt off full {full}, {said}");
    }
}

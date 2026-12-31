using System.Collections;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Silk.NET.Input;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

public static class ContainerScenarios
{
    public static IEnumerator Run(Entity player, Entity thief, Entity palm)
    {
        var inventory = ScenarioApp.Sys<InventorySystem>();
        var armor = ScenarioApp.Sys<ArmorPieceSystem>();
        var clicks = ScenarioApp.Sys<AltClickSystem>();
        var reach = ScenarioApp.Sys<HandReachSystem>();
        var hands = ScenarioApp.Sys<HandsSystem>();
        var active = HandsSystem.Active(player);
        var kit = inventory.AppliedTo(player)!;
        var belt = kit.PiecesBySocket["Waist"];
        string Click(Entity piece)
        {
            armor.TryWornPose(in piece.Get<ArmorPieceComponent>(), out var pos, out _);
            return clicks.Resolve(player, pos + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        }
        var remove = Click(belt);
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool held = HandsSystem.Held(active) == belt;
        Report.Check("wear.belt", held && !kit.PiecesBySocket.ContainsKey("Waist") && kit.Holsters.Count == 0 &&
            !player.Get<WornArmorComponent>().Pieces.Contains(belt), $"held {held}, {remove}");
        if (!held) yield break;
        thief.Get<TransformComponent>().Position = new(40, 0, 0);
        var interactions = ItemInteractionScenarios.Run(player, belt);
        while (interactions.MoveNext()) yield return null;
        hands.LetGo(player, belt);
        belt.Get<TransformComponent>().Position = new(500, 0, 0);
        var bag = armor.Equip(player, "Bag");
        bool model = bag.Get<ArmorPieceComponent>().Panels.Count > 0;
        var open = Click(bag);
        bool opening = HandReachSystem.Busy(player) && player.Get<HandReachComponent>().Duration == 1f;
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool opened = bag.Get<InventoryGridComponent>().IsOpen && bag.Get<ArmorPieceComponent>().Wearer == player &&
            HandsSystem.Held(active) == Entity.Null;
        var cells = ScenarioApp.Sys<BagGridSystem>();
        var sample = ScenarioApp.C.World.Create(new TransformComponent(), new FloorItemComponent(),
            new ItemComponent { CellsWide = 2, CellsHigh = 2 });
        sample.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position;
        bool grabbed = reach.Grab(player, sample);
        reach.Update(0.5f);
        reach.Update(0.01f);
        reach.Update(0.4f);
        bool edge = !cells.UseCell(player, player, bag, 3, 3) && HandsSystem.Held(active) == sample;
        Input.InjectKey(Key.AltLeft, true);
        yield return null;
        yield return null;
        var buttons = new List<Vector2>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<WidgetClickActionComponent, WidgetRectComponent>(), (Entity widget) =>
        {
            if (widget.Get<WidgetClickActionComponent>().Action != "bag:cell") return;
            var rect = widget.Get<WidgetRectComponent>();
            buttons.Add(rect.ComputedPosition + rect.ComputedSize * 0.5f);
        });
        if (buttons.Count == 16)
        {
            var center = buttons.OrderBy(v => v.Y).ThenBy(v => v.X).ElementAt(5);
            Input.InjectCursor(center);
            Input.InjectMouseButton(MouseButton.Left, true);
            yield return null;
            Input.InjectCursor(center);
            Input.InjectMouseButton(MouseButton.Left, false);
            yield return null;
            yield return null;
        }
        Input.InjectKey(Key.AltLeft, false);
        bool storing = HandReachSystem.Busy(player) && HandsSystem.Held(active) == sample;
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool stored = storing && buttons.Count == 16 && bag.Get<InventoryGridComponent>().At(1, 1)?.Item == sample && !reach.Loose(sample) &&
            bag.Get<InventoryGridComponent>().GridOf().FreeCells() == 12;
        var take = Click(bag);
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool removed = HandsSystem.Held(active) == bag && bag.Get<ArmorPieceComponent>().Wearer == Entity.Null;
        Report.Check("wear.bag", model && opening && opened && removed,
            $"model {model}, opening {opening}, opened {opened}, removed {removed}, {open}, {take}");
        if (!removed) yield break;
        bool kept = bag.Get<InventoryGridComponent>().At(2, 2)?.Item == sample;
        hands.SwitchHand(player);
        bool retrieving = cells.UseCell(player, player, bag, 2, 2);
        for (int i = 0; i < 180 && HandReachSystem.Busy(player); i++) yield return null;
        bool retrieved = HandsSystem.Held(HandsSystem.Active(player)) == sample &&
            bag.Get<InventoryGridComponent>().GridOf().FreeCells() == 16;
        Report.Check("bag.grid", grabbed && edge && stored && kept && retrieving && retrieved,
            $"buttons {buttons.Count}, grab {grabbed}, edge {edge}, stored {stored}, kept {kept}, retrieving {retrieving}, retrieved {retrieved}");
        hands.SwitchHand(player);
        hands.LetGo(player, bag);
        hands.LetGo(thief, HandsSystem.Held(palm));
        armor.Wear(player, bag);
        bag.Get<InventoryGridComponent>().IsOpen = false;
        thief.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position;
        bool Try(PickupAction action, bool win)
        {
            for (uint seed = 1; seed < 500; seed++)
            {
                var random = new SharedRandom(seed);
                if (SkillRules.Opposed(ref random, 37, 24, out _, out _) != win) continue;
                thief.Get<CombatActionComponent>().Random = new SharedRandom(seed);
                if (!reach.Grab(thief, bag, new PickupSource(player, Entity.Null, null, action)) ||
                    thief.Get<HandReachComponent>().Duration != 2f) return false;
                reach.Update(3f);
                reach.Update(0.01f);
                reach.Update(0.4f);
                return thief.Get<CombatActionComponent>().Random.Draws == random.Draws;
            }
            return false;
        }
        bool blocked = Try(PickupAction.Open, false) && !bag.Get<InventoryGridComponent>().IsOpen;
        bool success = Try(PickupAction.Open, true) && bag.Get<InventoryGridComponent>().IsOpen && HandsSystem.Held(palm) == Entity.Null;
        bool retained = Try(PickupAction.RemoveWear, false) && bag.Get<ArmorPieceComponent>().Wearer == player;
        bool stolen = Try(PickupAction.RemoveWear, true) && HandsSystem.Held(palm) == bag;
        Report.Check("wear.opposed", blocked && success && retained && stolen,
            $"blocked {blocked}, opened {success}, retained {retained}, stolen {stolen}");
    }
}

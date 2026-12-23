using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

public static class ItemInteractionScenarios
{
    public static IEnumerator Run(Entity actor, Entity belt)
    {
        var clicks = ScenarioApp.Sys<AltClickSystem>();
        var wear = ScenarioApp.Sys<WearSystem>();
        var inventory = ScenarioApp.Sys<InventorySystem>();
        var hands = ScenarioApp.Sys<HandsSystem>();
        var hand = HandsSystem.Active(actor);
        string Click(Vector3D<double> point) => clicks.Resolve(actor, point + new Vector3D<double>(0, 0, 2), -Vector3.UnitZ, true);
        var sockets = actor.Get<ArmorSocketsComponent>();
        bool fits = sockets.Find("Head") != null && sockets.Find("Chest") != null && wear.WearPoint(actor, belt, out _);
        wear.WearPoint(actor, belt, out var waist);
        var response = Click(waist);
        bool starts = HandReachSystem.Busy(actor) && HandsSystem.Held(hand) == belt;
        for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
        bool equipped = belt.Get<ArmorPieceComponent>().Wearer == actor && HandsSystem.Held(hand) == Entity.Null &&
            inventory.AppliedTo(actor)!.PiecesBySocket.GetValueOrDefault("Waist") == belt &&
            !SkeletonHierarchy.TryGetParent(belt, out _);
        Report.Check("wear.reequip", fits && starts && equipped, $"fit {fits}, started {starts}, worn {equipped}, {response}");
        if (!equipped) yield break;

        var knife = clicks.Proto.SpawnFromPrototype("KnifeItem");
        var target = ScenarioApp.C.World.Create(new TransformComponent(), new ItemComponent());
        var feet = actor.Get<TransformComponent>().Position;
        knife.Get<TransformComponent>().Position = feet + new Vector3D<double>(0.6, 0, 0);
        target.Get<TransformComponent>().Position = feet + new Vector3D<double>(-0.6, 0, 0);
        Click(knife.Get<TransformComponent>().Position);
        for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
        var use = Click(target.Get<TransformComponent>().Position);
        bool reaching = actor.Get<HandReachComponent>().Interaction is { } action && action.Hand == hand && action.Tool == knife;
        for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
        bool unchanged = HandsSystem.Held(hand) == knife && hands.FreeHands(actor) == 1 && !target.Has<ParentComponent>();
        Report.Check("item.use", reaching && unchanged, $"reaching {reaching}, unchanged {unchanged}, {use}");

        wear.SocketPoint(actor, sockets.Find("Waist")!, out waist);
        var stow = Click(waist);
        bool delayed = HandReachSystem.Busy(actor) && HandsSystem.Held(hand) == knife;
        for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
        bool stored = belt.Get<ContainerComponent>().Slots[0].Item == knife && HandsSystem.Held(hand) == Entity.Null &&
            inventory.AppliedTo(actor)!.Holsters.Any(h => h.Container == belt && h.Holster.Storage.Item == knife);
        Report.Check("item.stow", delayed && stored, $"delayed {delayed}, stored {stored}, {stow}");
        if (stored && inventory.TrySlotWorld(belt, 0, out var at, out _))
        {
            Click(at);
            for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
            hands.LetGo(actor, knife);
        }
        ScenarioApp.C.World.Destroy(target);
        ScenarioApp.C.World.Destroy(knife);
        foreach (var id in new[] { "SteelHelmet", "SteelBreastplate" })
        {
            var piece = clicks.Proto.SpawnFromPrototype(id);
            var socket = piece.Get<ArmorPieceComponent>().Socket;
            piece.Get<TransformComponent>().Position = actor.Get<TransformComponent>().Position + new Vector3D<double>(0.6, 0, 0);
            var pick = Click(piece.Get<TransformComponent>().Position);
            for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
            bool held = HandsSystem.Held(hand) == piece;
            wear.WearPoint(actor, piece, out var point);
            var putOn = Click(point);
            for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
            bool worn = piece.Get<ArmorPieceComponent>().Wearer == actor && HandsSystem.Held(hand) == Entity.Null;
            wear.SocketPoint(actor, sockets.Find(socket)!, out point);
            var remove = Click(point);
            for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
            bool removed = HandsSystem.Held(hand) == piece;
            Report.Check($"wear.{socket}", held && worn && removed, $"{pick} held {held}, {putOn} worn {worn}, {remove} removed {removed}");
            if (!removed) yield break;
            hands.LetGo(actor, piece);
            ScenarioApp.C.World.Destroy(piece);
        }
        wear.SocketPoint(actor, sockets.Find("Waist")!, out waist);
        Click(waist);
        for (int i = 0; i < 180 && HandReachSystem.Busy(actor); i++) yield return null;
    }
}

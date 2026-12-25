using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Machines;
using LiteNetLib;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Work on boards as this client asks for it: done here offline, and by the server online, whose answer is the board as it
/// is then. Also Alt-click on a device with a <see cref="ChipSocketComponent"/>, and hands taking what comes off a board.
/// </summary>
public sealed class BoardWorkRequestSystem : EntitySystem
{
    [Dependency] private BoardWorkSystem _work = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    /// <summary>Does it or asks the server to. Returns what is in the way, or null.</summary>
    public string? Do(Entity actor, Entity item, Entity machine, BoardDeed deed)
    {
        if (!_network.IsConnected) return _work.Do(actor, item, machine, deed);
        if (_work.Problem(item, machine, deed) is { } problem) return problem;
        NetEntity held = default;
        if (_network.Connection.ServerPeer is not { } server || !_registry.TryGetNetId(machine, out var on) || item != Entity.Null && !_registry.TryGetNetId(item, out held)) return "the server doesn't know it";
        Core.NetworkMessageManager.SendMessage(server, new BoardWorkMessage { Machine = on.Id, Held = item == Entity.Null ? 0 : held.Id, Deed = deed }, DeliveryMethod.ReliableOrdered);
        return null;
    }

    /// <summary>Tells the server which end a mount swung here is at. Until it answers, that is where it is.</summary>
    public void Swung(Entity actor, Entity machine, bool open)
    {
        if (!_network.IsConnected || machine.Get<BoardBayComponent>().MountOpen == open) return;
        if (Do(actor, Entity.Null, machine, new BoardDeed(open ? BoardAct.OpenMount : BoardAct.ShutMount)) == null) machine.Get<BoardBayComponent>().MountOpen = open;
    }

    [Event]
    public void OnUse(Entity<ChipSocketComponent> device, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || device.Owner != ev.Target) return;
        if (ev.Tool.Has<BoardPartItemComponent>()) ev.Handled = Do(ev.Actor, ev.Tool, device.Owner, new BoardDeed(BoardAct.InsertChip)) == null;
        else if (_work.Can(ev.Tool, BoardWorkSystem.Screw)) ev.Handled = Do(ev.Actor, ev.Tool, device.Owner, new BoardDeed(BoardAct.EjectChip)) == null;
    }

    /// <summary>Offline: into the hand if it can take it, else it falls. Online the server gives it its place.</summary>
    [Event]
    public void OnMade(ref BoardItemMadeEvent ev)
    {
        if (_network.IsConnected) return;
        var (actor, item, number) = (ev.Actor, ev.Item, ev.Hand);
        var hands = number == BoardItemMadeEvent.AnyHand ? HandsSystem.SelectFree(actor, item)
            : HandsSystem.All(actor).Where(hand => number >= 0 && ItemPlacements.HandIndex(actor, hand) == number).ToArray();
        if (hands.Length > 0 && _hands.Grip(actor, item, hands)) item.Get<TransformComponent>().Rotation = Quaternion.Identity;
        else _bodies.TryLoosen(item);
    }
}

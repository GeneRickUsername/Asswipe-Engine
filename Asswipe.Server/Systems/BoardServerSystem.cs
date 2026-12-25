using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Machines;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Players' work on machine boards: checks that the tool is in their hand and the board in reach, and does it (<see cref="BoardWorkSystem"/>).</summary>
public sealed class BoardServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private BoardWorkSystem _work = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<BoardWorkMessage>(OnWork);

    private void OnWork(NetPeer? peer, BoardWorkMessage message)
    {
        if (_net.ActiveSessions.FirstOrDefault(s => s.Peer == peer) is { } session) Receive(ItemServerSystem.ActorOf(session), message);
    }

    /// <summary>Does what a player asks for. Returns why not, or null.</summary>
    public string? Receive(Entity actor, in BoardWorkMessage message)
    {
        Entity machine = Find(message.Machine), held = Find(message.Held);
        string? problem = machine == Entity.Null || message.Held != 0 && held == Entity.Null ? "it is gone" : Refusal(actor, held, machine, message.Deed.Act) ?? _work.Do(actor, held, machine, message.Deed);
        if (problem == null) return null;
        LogInfo($"Board work {message.Deed.Act} on {message.Machine}: {problem}.");
        // Whoever asked has swung the mount already.
        if (machine != Entity.Null && machine.Has<BoardBayComponent>()) DirtyReliable<BoardBayComponent>(machine);
        return problem;
    }

    private Entity Find(uint id) => id != 0 && _registry.TryGetEntity(new NetEntity(id), out var e) && e.IsAlive() ? e : Entity.Null;

    private string? Refusal(Entity actor, Entity held, Entity machine, BoardAct act)
    {
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || !ActRules.CanAct(actor)) return "they can't act";
        if (!ItemPlacements.InActiveHand(Core.World, actor, held)) return "that isn't in their hand";
        bool device = act is BoardAct.InsertChip or BoardAct.EjectChip;
        if (device && ItemPlacements.Carrier(machine) is var carrier && carrier != Entity.Null && carrier != machine)
            return carrier == actor ? null : "someone else has it";
        var at = ItemPlacements.Root(machine);
        if (!at.Has<TransformComponent>()) return "it is nowhere";
        var point = !device && machine.Has<BoardBayComponent>() ? BoardBays.FrameOf(in machine.Get<TransformComponent>(), in machine.Get<BoardBayComponent>()).Center : at.Get<TransformComponent>().Position;
        return ItemPlacements.TorsoDistance(actor, point) <= ItemPlacements.ReachOf(actor) ? null : "too far";
    }
}

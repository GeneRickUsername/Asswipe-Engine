using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Spills;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Players' cleaning: checks that the tool is in their hands and what they clean is in reach, and does it.</summary>
public sealed class CleaningServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private CleaningSystem _cleaning = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 104;

    /// <summary>Seconds a player's tool can have saved up, so that late messages still count in full.</summary>
    private const float MostSaved = 0.5f;
    /// <summary>Most seconds, and longest stroke (m), of one message.</summary>
    private const float LongestTime = 0.2f, LongestStroke = 2f;

    private readonly Dictionary<ClientSession, float> _saved = new();

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<CleaningStrokeMessage>(OnStroke);
        Core.NetworkMessageManager.Subscribe<VesselExchangeMessage>(OnExchange);
    }

    public override void Update(float deltaTime)
    {
        foreach (var session in _saved.Keys.ToList())
            if (_net.ActiveSessions.Contains(session)) _saved[session] = MathF.Min(_saved[session] + deltaTime, MostSaved);
            else _saved.Remove(session);
    }

    private Entity Find(uint id) => id != 0 && _registry.TryGetEntity(new NetEntity(id), out var e) && e.IsAlive() ? e : Entity.Null;

    /// <summary>The sender, if they can act and hold that tool.</summary>
    private bool Holds(NetPeer? peer, uint toolId, out ClientSession session, out Entity actor, out Entity tool)
    {
        session = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)!;
        actor = session?.PlayerEntity ?? Entity.Null;
        tool = Find(toolId);
        return SkeletonHierarchy.IsAlive(actor) && actor.Has<TransformComponent>() && ActRules.CanAct(actor) && tool != Entity.Null &&
            tool.Has<ItemPlacementComponent>() && tool.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } at && at.Holder == actor;
    }

    private void OnStroke(NetPeer? peer, CleaningStrokeMessage message)
    {
        if (!Holds(peer, message.Tool, out var session, out var actor, out var tool) || !tool.Has<CleaningToolComponent>()) return;
        var feet = actor.Get<TransformComponent>().Position;
        float reach = tool.Get<CleaningToolComponent>().Reach + (float)ItemPlacements.ReachSlack;
        // Written so that numbers that aren't numbers fail too.
        if (!((message.To - feet).Length <= reach && (message.From - feet).Length <= reach && (message.From - message.To).Length <= LongestStroke) ||
            !(MathF.Abs(message.Normal.LengthSquared() - 1f) < 0.1f)) return;
        float seconds = MathF.Min(_saved.GetValueOrDefault(session, LongestTime), LongestTime);
        _saved[session] = _saved.GetValueOrDefault(session, LongestTime) - seconds;
        if (seconds > 0f) _cleaning.Stroke(tool, new CleaningStroke(message.From, message.To, Vector3.Normalize(message.Normal), seconds, message.Starts));
    }

    private void OnExchange(NetPeer? peer, VesselExchangeMessage message)
    {
        if (!Holds(peer, message.Tool, out _, out var actor, out var tool) || Find(message.Target) is var target && (target == Entity.Null || !target.Has<TransformComponent>())) return;
        // Not out of someone else's hands.
        if (ItemPlacements.Carrier(target) is var carrier && carrier != Entity.Null && carrier != actor && carrier != target) return;
        double reach = Math.Max(ItemPlacements.ReachOf(actor), tool.Has<CleaningToolComponent>() ? tool.Get<CleaningToolComponent>().Reach + ItemPlacements.ReachSlack : 0.0);
        if ((target.Get<TransformComponent>().Position - actor.Get<TransformComponent>().Position).Length <= reach) _cleaning.Exchange(tool, target);
    }
}

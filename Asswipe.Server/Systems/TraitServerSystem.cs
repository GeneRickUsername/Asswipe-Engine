using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Skills;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Changes skills, talents and attributes for admins. The server does it, and everyone gets the new numbers.</summary>
public sealed class TraitServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private TraitSystem _traits = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<TraitRequestMessage>(OnRequest);

    private void OnRequest(NetPeer? peer, TraitRequestMessage m)
    {
        if (peer == null || _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer) is not { } session) return;
        string text = "Admins only.";
        bool done = session.IsAdmin && Do(m, out text);
        Core.NetworkMessageManager.SendMessage(peer, new TraitAnswerMessage { Done = done, Text = text.Length > 200 ? text[..200] : text }, DeliveryMethod.ReliableOrdered);
        if (done) LogInfo($"Admin {peer.Address}, NetId {m.Target}: {text}");
    }

    private bool Do(TraitRequestMessage m, out string text)
    {
        text = "The server doesn't know who that is.";
        return _registry.TryGetEntity(new NetEntity(m.Target), out var who) && who.IsAlive() && _traits.Change(who, m.Change, out text);
    }
}

using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Space;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Stamps levels for admins, and takes them to and away. The server does the work, and everyone sees it.</summary>
public sealed class LevelStampServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<StampRequestMessage>(OnRequest);

    private void OnRequest(NetPeer? peer, StampRequestMessage m)
    {
        if (peer == null || _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer) is not { } session) return;
        string text = "Admins only.";
        bool done = session.IsAdmin && Do(session, m, out text);
        Core.NetworkMessageManager.SendMessage(peer, new StampAnswerMessage { Done = done, Text = text.Length > 200 ? text[..200] : text }, DeliveryMethod.ReliableOrdered);
        if (done) LogInfo($"Admin {peer.Address}: {text}");
    }

    private bool Do(ClientSession session, StampRequestMessage m, out string text)
    {
        var stamp = Entity.Null;
        if (m.Stamp != 0 && (!_registry.TryGetEntity(new NetEntity(m.Stamp), out stamp) || !stamp.IsAlive() || !stamp.Has<LevelStampStateComponent>())) { text = "There is no such stamp."; return false; }
        switch (m.Request)
        {
            case StampRequest.Make:
                // Only the server's own maps, never a path.
                if (!m.IsFinite || MapFiles.List().All(f => !f.Id.Equals(m.What.Level, StringComparison.OrdinalIgnoreCase))) { text = $"There is no level '{m.What.Level}'."; return false; }
                var at = new TransformComponent { Position = m.At, Rotation = m.Turn.LengthSquared() > 1e-6f ? Quaternion.Normalize(m.Turn) : Quaternion.Identity };
                if (!_stamps.Replace(stamp, m.What, at, mapInit: true, out text)) return false;
                text = $"Stamped '{m.What.Level}'.";
                return true;
            case StampRequest.Go when stamp != Entity.Null:
                if (!_stamps.TryEntrance(stamp, out var to, out text)) return false;
                if (!SkeletonHierarchy.IsAlive(session.PlayerEntity)) { text = "You have no body to send there."; return false; }
                _spaces.Cross(session.PlayerEntity, to, Quaternion.Identity);
                Dirty<TransformComponent>(session.PlayerEntity);
                text = $"Went to '{stamp.Get<LevelStampComponent>().Level}'.";
                return true;
            case StampRequest.Remove when stamp != Entity.Null:
                string level = stamp.Get<LevelStampComponent>().Level;
                if (!_stamps.Remove(stamp, out text)) return false;
                text = $"Removed '{level}'.";
                return true;
            default:
                text = "There is no such stamp.";
                return false;
        }
    }
}

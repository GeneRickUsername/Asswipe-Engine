using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Wormholes;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Passes on what players say to whoever may hear it: ghosts hear everyone, the living hear the living near them, and a
/// ghost's voice never reaches a living player's machine. The sound itself is not opened here.
/// </summary>
public sealed class VoiceServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private WormholeSystem _wormholes = default!;

    private sealed class Allowance
    {
        public double Packets, At;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClientSession, Allowance> _allowances = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private VoiceChatPrototype _settings = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<VoiceMessage>(OnVoice);

    private void OnVoice(NetPeer? peer, VoiceMessage voice)
    {
        _settings ??= Proto.TryIndex<VoiceChatPrototype>(VoiceChatPrototype.DefaultId) ?? new VoiceChatPrototype();
        if (peer == null || voice.Data.Length == 0 || voice.Data.Length > _settings.MaxPacketBytes) return;
        var speaker = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer);
        if (speaker == null || !Allow(speaker)) return;

        bool ghost = voice.Ghost || GhostRules.IsGhost(speaker);
        var body = speaker.PlayerEntity;
        // A body that died on the server a moment before its client noticed: the voice comes from where it lies.
        bool placed = !voice.Ghost && Placed(body);
        if (!placed && !Finite(voice.Position)) return;
        var from = placed ? PositionOf(body) : voice.Position;
        var heard = new HeardVoiceMessage
        {
            Speaker = peer.Id,
            BodyNetId = placed && body.Has<NetworkIdComponent>() ? body.Get<NetworkIdComponent>().NetId.Id : 0,
            Position = from, Sequence = voice.Sequence, Last = voice.Last, Data = voice.Data,
        };

        float range = _settings.MaxDistance + _settings.RelayMargin;
        foreach (var listener in _net.ActiveSessions)
        {
            if (listener == speaker) continue;
            bool listenerGhost = GhostRules.IsGhost(listener);
            if (!GhostRules.CanPerceive(listenerGhost, ghost)) continue;
            // Only a ghost's own machine knows where it is, so ghosts get everything and drop what is too far.
            if (!listenerGhost && Placed(listener.PlayerEntity) && Wormhole.Apparent(_wormholes.Open, PositionOf(listener.PlayerEntity).ToDouble(), from.ToDouble(), out _) > range) continue;
            Core.NetworkMessageManager.SendMessage(listener.Peer, heard, DeliveryMethod.Unreliable);
        }
    }

    private bool Allow(ClientSession speaker)
    {
        double now = _clock.Elapsed.TotalSeconds;
        var allowance = _allowances.GetValue(speaker, _ => new Allowance { Packets = _settings.PacketBurst, At = now });
        allowance.Packets = Math.Min(_settings.PacketBurst, allowance.Packets + (now - allowance.At) * _settings.MaxPacketsPerSecond);
        allowance.At = now;
        if (allowance.Packets < 1) return false;
        allowance.Packets--;
        return true;
    }

    private static bool Placed(Entity body) => body != Entity.Null && body.IsAlive() && body.Has<TransformComponent>();
    private static Vector3 PositionOf(Entity body) => SkeletonHierarchy.ComputeWorldMatrix(body).GetTranslation().ToFloat();
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

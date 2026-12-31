using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Data.Audio;
using Asswipe.Shared.Systems.Audio;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Passes on what players say to whoever may hear it: ghosts hear everyone, the living hear the living near them, and a
/// ghost's voice never reaches a living player's machine. A comm unit that hears someone alive says it again at every other one on
/// its channel. The sound itself is not opened here.
/// </summary>
public sealed class VoiceServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private CommSystem _comms = default!;

    private sealed class Allowance
    {
        public double Packets, At;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClientSession, Allowance> _allowances = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private VoiceChatPrototype _settings = default!;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<VoiceMessage>(OnVoice);
        Core.NetworkMessageManager.Subscribe<CommChannelMessage>(OnTune);
    }

    private void OnTune(NetPeer? peer, CommChannelMessage message)
    {
        if (_net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity is { } body && Placed(body) && !GhostRules.IsGhost(body)) _comms.Tune(body, message.Channel);
    }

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
            Position = from, Sequence = voice.Sequence, Last = voice.Last, Wet = voice.Wet, Data = voice.Data,
        };

        float range = _settings.MaxDistance + _settings.RelayMargin;
        var saying = ghost ? [] : _comms.Answering(body, from);
        foreach (var listener in _net.ActiveSessions)
        {
            if (listener == speaker) continue;
            bool listenerGhost = GhostRules.IsGhost(listener);
            if (!GhostRules.CanPerceive(listenerGhost, ghost)) continue;
            // Only a ghost's own machine knows where it is, so ghosts get everything and drop what is too far.
            if (listenerGhost || !Placed(listener.PlayerEntity)) { Send(listener, heard); continue; }
            var at = PositionOf(listener.PlayerEntity);
            if (_comms.Apart(at, from, range) <= range) Send(listener, heard);
            if (CommNet.Nearest(saying, listener.PlayerEntity, unit => _comms.Apart(at, unit, _comms.Net.Carries + _settings.RelayMargin), _settings.RelayMargin) is { } comm)
                Send(listener, heard with { BodyNetId = GetNetEntity(comm.Holder).Id, Position = comm.At, Comm = comm.Carries });
        }
    }

    private void Send(ClientSession to, in HeardVoiceMessage heard) => Core.NetworkMessageManager.SendMessage(to.Peer, heard, DeliveryMethod.Unreliable);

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
    private static Vector3D<double> PositionOf(Entity body) => SkeletonHierarchy.ComputeWorldMatrix(body).GetTranslation();
    private static bool Finite(in Vector3D<double> v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

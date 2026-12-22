using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Voice;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Networking;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Audio;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Sends what this player says to the server. The microphone is only open while there is someone to talk to (in a server, as
/// a body or a ghost) and it isn't muted, or during <see cref="Echo"/>.
/// </summary>
public sealed class VoiceSendSystem : EntitySystem, IDisposable
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;
    [Dependency] private VoicePlaybackSystem _playback = default!;
    [Dependency] private CameraSystem _camera = default!;

    /// <summary>How far ahead (m) one's own voice comes from in the echo test.</summary>
    private const float EchoDistance = 2f;

    private Microphone? _microphone;
    private ushort _sequence;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public VoiceSettings Settings { get; private set; } = new();
    /// <summary>Hear yourself instead of being heard, to try the microphone.</summary>
    public bool Echo { get; set; }
    public bool Wanted => Echo || _network.IsConnected && (_player.LocalPlayer != Entity.Null || IsGhost);
    public bool Talking => _microphone?.Talking == true;
    /// <summary>There is no microphone. It is tried again after muting and unmuting.</summary>
    public bool Failed => _microphone?.Failed == true;

    private bool IsGhost => AdminGhostSystem.FindGhost(Core.World) != Entity.Null
        || SkeletonHierarchy.IsAlive(_player.LocalPlayer) && _player.LocalPlayer.Has<DeadComponent>();

    public override void RegisterSystem()
    {
        Settings = VoiceSettings.Load(LogWarning);
        _playback.Volume = Settings.Volume;
    }

    /// <summary>Changes the settings, saves them and starts the microphone afresh.</summary>
    public void Change(Action<VoiceSettings> change)
    {
        change(Settings);
        Settings.Save(LogWarning);
        _playback.Volume = Settings.Volume;
        Close();
    }

    public override void Update(float deltaTime)
    {
        if (InputActions.IsPressed(GameAction.MuteVoice)) Change(s => s.Muted = !s.Muted);
        if (!Wanted || Settings.Muted) { Close(); return; }

        _microphone ??= new Microphone(_playback.Tuning, Settings.Device, LogWarning);
        _microphone.PushToTalk = Settings.PushToTalk;
        _microphone.KeyDown = InputActions.IsDown(GameAction.Talk);
        while (_microphone.TryTake(out var frame)) Send(frame);
    }

    private void Send(VoiceFrame frame)
    {
        ushort sequence = _sequence++;
        if (_camera.GetCamera().transform is not { } camera) return;
        var eye = camera.WorldMatrix.GetTranslation().ToFloat();
        if (Echo)
        {
            var ahead = Vector3D.TransformNormal(-Vector3D<double>.UnitZ, camera.WorldMatrix).ToFloat() * EchoDistance;
            _playback.Hear(VoicePlaybackSystem.Self, 0, eye + ahead, sequence, frame);
            return;
        }
        if (_network.Connection.ServerPeer is not { } server) return;
        Core.NetworkMessageManager.SendMessage(server, new VoiceMessage
        {
            Sequence = sequence, Last = frame.Last, Ghost = IsGhost, Position = eye, Data = frame.Data,
        }, DeliveryMethod.Unreliable);
    }

    private void Close()
    {
        _microphone?.Dispose();
        _microphone = null;
    }

    public void Dispose() => Close();
}

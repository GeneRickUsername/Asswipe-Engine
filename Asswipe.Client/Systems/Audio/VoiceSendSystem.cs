using Asswipe.Client.Audio;
using Asswipe.Shared.Systems.Body;
using Asswipe.Engine.Extensions;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Voice;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Networking;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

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
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundWaterSystem _water = default!;
    [Dependency] private AudioSettingsSystem _options = default!;

    /// <summary>How far ahead (m) one's own voice comes from in the echo test.</summary>
    private const float EchoDistance = 2f;

    private Microphone? _microphone;
    private ushort _sequence;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Hear yourself instead of being heard, to try the microphone. Works while muted, and without a key.</summary>
    public bool Echo { get; set; }
    public bool Wanted => Echo || _network.IsConnected && (_player.LocalPlayer != Entity.Null || IsGhost);
    public bool Talking => _microphone?.Talking == true;
    /// <summary>There is no microphone. It is tried again after muting and unmuting.</summary>
    public bool Failed => _microphone?.Failed == true;

    /// <summary>How loud the microphone is right now, in dB.</summary>
    public float Level => _microphone?.Level ?? float.NegativeInfinity;

    private bool IsGhost => AdminGhostSystem.FindGhost(Core.World) != Entity.Null
        || SkeletonHierarchy.IsAlive(_player.LocalPlayer) && _player.LocalPlayer.Has<DeadComponent>();

    public override void Update(float deltaTime)
    {
        if (InputActions.IsPressed(GameAction.MuteVoice)) _options.Change(s => s.Muted = !s.Muted);
        var options = _options.Current;
        if (!Wanted || options.Muted && !Echo) { Close(); return; }

        if (_microphone != null && _microphone.Device != options.MicrophoneDevice) Close();
        _microphone ??= new Microphone(_playback.Tuning, options.MicrophoneDevice, LogWarning);
        _microphone.Volume = options.Microphone;
        _microphone.PushToTalk = options.PushToTalk && !Echo;
        _microphone.KeyDown = InputActions.IsDown(GameAction.Talk);
        while (_microphone.TryTake(out var frame)) Send(frame);
    }

    private void Send(VoiceFrame frame)
    {
        bool wet = MouthUnder(_player.LocalPlayer);
        // Without a breath left there is nothing to talk with.
        if (wet && !Breath.Speak(ref _player.LocalPlayer.Get<BreathingComponent>(), VoiceFrame.Samples / (float)AudioFormat.SampleRate)) return;
        ushort sequence = _sequence++;
        if (Echo)
        {
            _playback.Hear(VoicePlaybackSystem.Self, 0, _sound.Listener + (_sound.Forward * EchoDistance).ToDouble(), sequence, frame, wet: wet);
            return;
        }
        if (_network.Connection.ServerPeer is not { } server) return;
        Core.NetworkMessageManager.SendMessage(server, new VoiceMessage
        {
            Sequence = sequence, Last = frame.Last, Ghost = IsGhost, Wet = wet, Position = _sound.Listener, Data = frame.Data,
        }, DeliveryMethod.Unreliable);
    }

    /// <summary>Whether someone's bare mouth is under water. Whoever has air there breathes, and talks as ever.</summary>
    private bool MouthUnder(Entity body) => SkeletonHierarchy.IsAlive(body) && !body.Has<DeadComponent>() && body.Has<BreathingComponent>()
        && body.Get<BreathingComponent>() is var breath && breath.AirShare < breath.HoldsBelow && _water.Under(Breath.HeadOf(body, breath)) > 0.5f;

    private void Close()
    {
        _microphone?.Dispose();
        _microphone = null;
    }

    public void Dispose() => Close();
}

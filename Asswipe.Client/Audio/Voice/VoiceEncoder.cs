using Asswipe.Shared.Prototypes.Audio;
using Concentus;
using Concentus.Enums;

namespace Asswipe.Client.Audio.Voice;

/// <summary>
/// Turns the microphone's signal into <see cref="VoiceFrame"/>s while its owner talks: decides what is speech, evens out
/// the level and compresses it.
/// </summary>
public sealed class VoiceEncoder
{
    /// <summary>Samples over which it fades in and out, so a key press doesn't click.</summary>
    private const int Ramp = VoiceFrame.Samples / 4;

    private readonly VoiceChatPrototype _tuning;
    private readonly VoiceGate _gate;
    private readonly IOpusEncoder _opus;
    private readonly float[] _previous = new float[VoiceFrame.Samples], _work = new float[VoiceFrame.Samples];
    private readonly byte[] _packet;
    private float _boost;

    /// <summary>On top of the evening out.</summary>
    public float Volume { get; set; } = 1f;
    /// <summary>What it makes is being heard.</summary>
    public bool Talking { get; private set; }

    static VoiceEncoder() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public VoiceEncoder(VoiceChatPrototype tuning)
    {
        _tuning = tuning;
        _gate = new VoiceGate(tuning);
        _packet = new byte[tuning.MaxPacketBytes];
        _opus = OpusCodecFactory.CreateEncoder(AudioFormat.SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _opus.Bitrate = tuning.Bitrate;
        _opus.UseInbandFEC = true;
        _opus.PacketLossPercent = tuning.ExpectedLoss;
    }

    /// <param name="samples">The next <see cref="VoiceFrame.Samples"/> samples.</param>
    /// <param name="key">Whether the talk key is down, or null to listen for speech instead.</param>
    /// <param name="send">Gets each frame there is to send.</param>
    public void Process(ReadOnlySpan<float> samples, bool? key, Action<VoiceFrame> send)
    {
        float level = VoiceGate.LevelOf(samples);
        bool speech = _gate.Next(level);
        bool talk = key ?? speech;
        if (speech)
        {
            float wanted = Math.Clamp(_tuning.TargetLevel - level, -_tuning.MaxCut, _tuning.MaxBoost);
            _boost += (wanted - _boost) * VoiceFrame.Samples / (AudioFormat.SampleRate * _tuning.LevelTime);
        }

        if (talk && !Talking)
        {
            // The start of a word is often what opened it, so the frame before goes too.
            if (key == null) Send(_previous, starts: true, ends: false, send);
            Send(samples, starts: key != null, ends: false, send);
        }
        else if (Talking) Send(samples, starts: false, ends: !talk, send);
        Talking = talk;
        samples.CopyTo(_previous);
    }

    private void Send(ReadOnlySpan<float> samples, bool starts, bool ends, Action<VoiceFrame> send)
    {
        float gain = Volume * MathF.Pow(10f, _boost / 20f);
        for (int i = 0; i < _work.Length; i++)
        {
            float fade = starts && i < Ramp ? (float)i / Ramp : 1f;
            if (ends) fade = MathF.Min(fade, (float)(_work.Length - 1 - i) / Ramp);
            _work[i] = Math.Clamp(samples[i] * gain * fade, -1f, 1f);
        }
        int bytes = _opus.Encode(_work, VoiceFrame.Samples, _packet, _packet.Length);
        if (bytes > 0) send(new VoiceFrame(_packet.AsSpan(0, bytes).ToArray(), ends));
    }
}

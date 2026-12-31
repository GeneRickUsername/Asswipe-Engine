using System.Numerics;
using Asswipe.Client.Audio.Synth;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>Logical mix bus for independent volume scaling.</summary>
public enum AudioBus : byte { Sfx, Voice, Ambience, Ui }

/// <summary>
/// Mixes every voice down to stereo. The game thread starts, aims and stops voices; the output's thread calls
/// <see cref="Render"/>. Each voice has a lock of its own, held only while that voice is rendered, so the game thread
/// waits for one voice at most and never for the whole block.
/// </summary>
public sealed class AudioMixer
{
    private const int Block = 256;
    /// <summary>Seconds in which paths cover most of the way to where they are sent.</summary>
    private const float FollowTime = 0.06f;
    private static readonly float Follow = 1f - MathF.Exp(-Block / (FollowTime * AudioFormat.SampleRate));

    /// <summary>Guards what the two threads pass each other about the reverb.</summary>
    private readonly object _sync = new();
    private Vector3 _decay, _reverbGain;
    private readonly MixerVoice[] _voices;
    private readonly LateReverb _reverb = new();
    private readonly Limiter _limiter = new();
    private readonly float[] _dry = new float[Block], _left = new float[Block], _right = new float[Block], _send = new float[Block];
    private float _master = 1f, _targetMaster = 1f;
    private float _sfx = 1f, _voice = 1f, _ambience = 1f, _ui = 1f;

    public AudioMixer(int voices)
    {
        _voices = new MixerVoice[Math.Max(1, voices)];
        for (int i = 0; i < _voices.Length; i++) _voices[i] = new MixerVoice();
        _reverbGain = _reverb.InputGain;
    }

    public float MasterVolume
    {
        get => _targetMaster;
        set => _targetMaster = Math.Clamp(value, 0f, 2f);
    }

    public float SfxVolume { get => _sfx; set => _sfx = Math.Clamp(value, 0f, 2f); }
    public float VoiceVolume { get => _voice; set => _voice = Math.Clamp(value, 0f, 2f); }
    public float AmbienceVolume { get => _ambience; set => _ambience = Math.Clamp(value, 0f, 2f); }
    public float UiVolume { get => _ui; set => _ui = Math.Clamp(value, 0f, 2f); }

    public float BusVolume(AudioBus bus) => bus switch
    {
        AudioBus.Voice => _voice,
        AudioBus.Ambience => _ambience,
        AudioBus.Ui => _ui,
        _ => _sfx,
    };

    public int ActiveVoices => _voices.Count(v => v.Active);

    /// <summary>
    /// Starts a sound. When every voice is busy it takes over the least important one, or, if it is itself the least
    /// important, isn't played (an invalid handle).
    /// </summary>
    public VoiceHandle Play(ISoundGenerator source, EarMix mix, float loudness, float priority)
    {
        int at = Array.FindIndex(_voices, v => !v.Active);
        if (at < 0)
        {
            float least = float.MaxValue;
            for (int i = 0; i < _voices.Length; i++)
            {
                float importance;
                lock (_voices[i].Sync) importance = _voices[i].Active ? _voices[i].Importance : 0f;
                if (importance >= least) continue;
                least = importance;
                at = i;
            }
            if (at < 0 || least >= loudness * priority) return default;
        }
        Vector3 reverbGain;
        lock (_sync) reverbGain = _reverbGain;
        var voice = _voices[at];
        lock (voice.Sync)
        {
            voice.Start(source, mix, priority, reverbGain);
            return new VoiceHandle(at, voice.Generation);
        }
    }

    private MixerVoice? Find(VoiceHandle handle)
    {
        if (!handle.IsValid) return null;
        var voice = _voices[handle.Index];
        return voice.Active && voice.Generation == handle.Generation ? voice : null;
    }

    /// <summary>Whether it, or an echo of it, is still sounding.</summary>
    public bool IsPlaying(VoiceHandle handle) => Find(handle) != null;

    /// <summary>Moves a sound's paths. Returns whether it is still playing.</summary>
    public bool Aim(VoiceHandle handle, EarMix mix)
    {
        if (Find(handle) is not { } voice) return false;
        lock (voice.Sync)
        {
            // It may have ended while we waited for it.
            if (Find(handle) == null) return false;
            voice.Aim(mix);
            return true;
        }
    }

    public void Stop(VoiceHandle handle, float fadeSeconds = 0.1f)
    {
        if (Find(handle) is not { } voice) return;
        lock (voice.Sync) Find(handle)?.Stop(fadeSeconds);
    }

    /// <summary>Cuts everything off (leaving a map).</summary>
    public void StopAll()
    {
        foreach (var voice in _voices)
            lock (voice.Sync)
                if (voice.Active) voice.Stop(0.05f);
    }

    /// <param name="decay">Seconds for the reverb to fall by 60 dB [low, mid, high].</param>
    public void SetReverb(Vector3 decay)
    {
        lock (_sync) _decay = decay;
    }

    /// <summary>Fills <paramref name="stereo"/> (left, right, left, right...) with the next stretch of sound.</summary>
    public void Render(Span<float> stereo)
    {
        while (stereo.Length >= 2)
        {
            int frames = Math.Min(Block, stereo.Length / 2);
            RenderBlock(stereo[..(frames * 2)]);
            stereo = stereo[(frames * 2)..];
        }
    }

    private void RenderBlock(Span<float> stereo)
    {
        int frames = stereo.Length / 2;
        var left = _left.AsSpan(0, frames);
        var right = _right.AsSpan(0, frames);
        var send = _send.AsSpan(0, frames);
        left.Clear();
        right.Clear();
        send.Clear();
        lock (_sync) _reverb.SetDecay(_decay);
        foreach (var voice in _voices)
        {
            if (!voice.Active) continue;
            lock (voice.Sync) voice.Render(_dry.AsSpan(0, frames), left, right, send, _reverb.InputGain, Follow);
        }
        _reverb.Render(send, left, right);
        lock (_sync) _reverbGain = _reverb.InputGain;
        float step = (_targetMaster - _master) / frames;
        for (int i = 0; i < frames; i++)
        {
            _master += step;
            float l = left[i] * _master, r = right[i] * _master;
            _limiter.Process(ref l, ref r);
            stereo[i * 2] = l;
            stereo[i * 2 + 1] = r;
        }
    }
}

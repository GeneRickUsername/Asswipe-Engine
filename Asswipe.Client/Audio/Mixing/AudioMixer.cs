using System.Numerics;
using Asswipe.Client.Audio.Synth;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// Mixes every voice down to stereo. The game thread starts, aims and stops voices; the output's thread calls
/// <see cref="Render"/>. One lock guards both, held for a block (5 ms of sound) at a time.
/// </summary>
public sealed class AudioMixer
{
    private const int Block = 256;
    /// <summary>Seconds in which paths cover most of the way to where they are sent.</summary>
    private const float FollowTime = 0.06f;
    private static readonly float Follow = 1f - MathF.Exp(-Block / (FollowTime * AudioFormat.SampleRate));

    private readonly object _sync = new();
    private readonly MixerVoice[] _voices;
    private readonly LateReverb _reverb = new();
    private readonly Limiter _limiter = new();
    private readonly float[] _dry = new float[Block], _left = new float[Block], _right = new float[Block], _send = new float[Block];
    private float _master = 1f, _targetMaster = 1f;

    public AudioMixer(int voices)
    {
        _voices = new MixerVoice[Math.Max(1, voices)];
        for (int i = 0; i < _voices.Length; i++) _voices[i] = new MixerVoice();
    }

    public float MasterVolume
    {
        get => _targetMaster;
        set => _targetMaster = Math.Clamp(value, 0f, 2f);
    }

    public int ActiveVoices
    {
        get
        {
            lock (_sync) return _voices.Count(v => v.Active);
        }
    }

    /// <summary>
    /// Starts a sound. When every voice is busy it takes over the least important one, or, if it is itself the least
    /// important, isn't played (an invalid handle).
    /// </summary>
    public VoiceHandle Play(ISoundGenerator source, EarMix mix, float loudness, float priority)
    {
        lock (_sync)
        {
            int at = Array.FindIndex(_voices, v => !v.Active);
            if (at < 0)
            {
                float least = float.MaxValue;
                for (int i = 0; i < _voices.Length; i++)
                {
                    float importance = _voices[i].Importance;
                    if (importance >= least) continue;
                    least = importance;
                    at = i;
                }
                if (at < 0 || least >= loudness * priority) return default;
            }
            _voices[at].Start(source, mix, priority, _reverb.InputGain);
            return new VoiceHandle(at, _voices[at].Generation);
        }
    }

    private MixerVoice? Find(VoiceHandle handle)
    {
        if (!handle.IsValid) return null;
        var voice = _voices[handle.Index];
        return voice.Active && voice.Generation == handle.Generation ? voice : null;
    }

    /// <summary>Whether it, or an echo of it, is still sounding.</summary>
    public bool IsPlaying(VoiceHandle handle)
    {
        lock (_sync) return Find(handle) != null;
    }

    /// <summary>Moves a sound's paths. Returns whether it is still playing.</summary>
    public bool Aim(VoiceHandle handle, EarMix mix)
    {
        lock (_sync)
        {
            var voice = Find(handle);
            voice?.Aim(mix);
            return voice != null;
        }
    }

    public void Stop(VoiceHandle handle, float fadeSeconds = 0.1f)
    {
        lock (_sync) Find(handle)?.Stop(fadeSeconds);
    }

    /// <summary>Cuts everything off (leaving a map).</summary>
    public void StopAll()
    {
        lock (_sync)
            foreach (var voice in _voices)
                if (voice.Active) voice.Stop(0.05f);
    }

    /// <param name="decay">Seconds for the reverb to fall by 60 dB [low, mid, high].</param>
    public void SetReverb(Vector3 decay)
    {
        lock (_sync) _reverb.SetDecay(decay);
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
        lock (_sync)
        {
            foreach (var voice in _voices)
                if (voice.Active) voice.Render(_dry.AsSpan(0, frames), left, right, send, _reverb.InputGain, Follow);
            _reverb.Render(send, left, right);
        }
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

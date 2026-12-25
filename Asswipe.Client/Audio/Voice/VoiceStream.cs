using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Prototypes.Audio;
using Concentus;

namespace Asswipe.Client.Audio.Voice;

/// <summary>
/// One speaker's voice as a sound for the mixer. Frames wait here a moment so that late and swapped ones still play in order;
/// lost ones are rebuilt from the next, or guessed. The game thread adds frames, the audio thread plays them.
/// </summary>
public sealed class VoiceStream : ISoundGenerator
{
    /// <summary>A sequence number further off than this is a new start, not a late or lost frame.</summary>
    private const int Horizon = 50;

    private readonly object _sync = new();
    private readonly IOpusDecoder _opus;
    private readonly Dictionary<ushort, VoiceFrame> _waiting = new();
    private readonly float[] _pcm = new float[VoiceFrame.Samples];
    private readonly int _delay, _maxWaiting, _maxGuesses, _idleLimit;
    private readonly Gurgle _gurgle;
    private int _at = VoiceFrame.Samples, _waited, _idle, _guesses;
    private ushort _next;
    private bool _started, _playing;

    /// <summary>The mouth it comes from is under water.</summary>
    public volatile bool Wet;

    /// <summary>It has gone quiet and left the mixer; <see cref="Resume"/> and play it again when there is more.</summary>
    public bool Finished { get; private set; } = true;
    public bool HasFrames { get { lock (_sync) return _waiting.Count > 0; } }

    static VoiceStream() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public VoiceStream(VoiceChatPrototype tuning)
    {
        _opus = OpusCodecFactory.CreateDecoder(AudioFormat.SampleRate, 1);
        _gurgle = new Gurgle(tuning);
        _delay = (int)(tuning.Delay * AudioFormat.SampleRate);
        _maxWaiting = Math.Clamp((int)(tuning.MaxDelay * AudioFormat.SampleRate) / VoiceFrame.Samples, 2, Horizon);
        _maxGuesses = tuning.MaxGuesses;
        _idleLimit = (int)(tuning.IdleTime * AudioFormat.SampleRate);
    }

    public void Resume()
    {
        lock (_sync)
        {
            Finished = false;
            _idle = 0;
        }
    }

    public void Push(ushort sequence, VoiceFrame frame)
    {
        lock (_sync)
        {
            int ahead = (short)(sequence - _next);
            if (!_started || Math.Abs(ahead) > Horizon)
            {
                _waiting.Clear();
                _opus.ResetState();
                _next = sequence;
                _started = true;
                Wait();
            }
            else if (ahead < 0) return; // its moment has passed
            _waiting[sequence] = frame;
            for (; _waiting.Count > _maxWaiting; _next++) _waiting.Remove(_next);
        }
    }

    public bool Render(Span<float> output)
    {
        lock (_sync)
        {
            while (output.Length > 0)
            {
                if (_at == VoiceFrame.Samples && !NextFrame())
                {
                    if (_waiting.Count > 0) _waited += output.Length;
                    _idle += output.Length;
                    Finished = _idle > _idleLimit;
                    return !Finished;
                }
                int count = Math.Min(output.Length, VoiceFrame.Samples - _at);
                for (int i = 0; i < count; i++) output[i] += _gurgle.Next(_pcm[_at + i], Wet);
                _at += count;
                output = output[count..];
            }
            return true;
        }
    }

    private void Wait()
    {
        _playing = false;
        _waited = 0;
        _guesses = 0;
    }

    private bool NextFrame()
    {
        if (!_playing)
        {
            if (_waiting.Count == 0 || _waited < _delay) return false;
            _playing = true;
            while (!_waiting.ContainsKey(_next)) _next++;
        }

        if (_waiting.Remove(_next, out var frame))
        {
            Decode(frame.Data, rebuild: false);
            _next++;
            _guesses = 0;
            if (frame.Last) Wait();
        }
        else if (_waiting.TryGetValue((ushort)(_next + 1), out var after))
        {
            Decode(after.Data, rebuild: true);
            _next++;
        }
        else if (_guesses < _maxGuesses)
        {
            Decode(default, rebuild: false);
            _next++;
            _guesses++;
        }
        else
        {
            // They stopped without saying so. What was guessed was never sent, so those numbers are still to come.
            _next -= (ushort)_guesses;
            Wait();
            return false;
        }
        _at = 0;
        _idle = 0;
        return true;
    }

    /// <param name="rebuild">Make the frame before this data from the spare copy in it.</param>
    private void Decode(ReadOnlySpan<byte> data, bool rebuild)
    {
        try
        {
            int made = _opus.Decode(data, _pcm, VoiceFrame.Samples, rebuild);
            if (made < VoiceFrame.Samples) _pcm.AsSpan(Math.Max(0, made)).Clear();
        }
        catch (Exception)
        {
            // Another player's machine made this data; nonsense is silence.
            Array.Clear(_pcm);
        }
    }
}

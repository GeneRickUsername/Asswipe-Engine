using System.Collections.Concurrent;
using Asswipe.Shared.Prototypes.Audio;
using Silk.NET.OpenAL;
using Silk.NET.OpenAL.Extensions.EXT;

namespace Asswipe.Client.Audio.Voice;

/// <summary>
/// The open microphone, listened to and compressed on a thread of its own. Make one to start recording and dispose it to
/// close the device; nothing is recorded in between.
/// </summary>
public sealed unsafe class Microphone : IDisposable
{
    /// <summary>What the driver keeps if this thread is held up, and how many frames wait for the game to send them.</summary>
    private const int DriverFrames = 10, MaxWaiting = 10;
    private const int PollMs = 4;
    private const float Quiet = -100f;
    /// <summary>A device that delivers nothing for this long has been unplugged.</summary>
    private const int SilentPolls = 3000 / PollMs;

    private readonly VoiceChatPrototype _tuning;
    private readonly string _device;
    private readonly Action<string> _log;
    private readonly ConcurrentQueue<VoiceFrame> _frames = new();
    private volatile bool _stop, _failed, _talking, _pushToTalk, _keyDown;

    private volatile float _volume = 1f, _level = Quiet;

    /// <summary>There is no microphone, or it went away.</summary>
    public bool Failed => _failed;
    public bool Talking => _talking && !_failed;
    /// <summary>Only while <see cref="KeyDown"/>, instead of whenever there is speech.</summary>
    public bool PushToTalk { set => _pushToTalk = value; }
    public bool KeyDown { set => _keyDown = value; }
    public float Volume { set => _volume = value; }
    /// <summary>How loud it is right now, in dB (0 = the most it can deliver).</summary>
    public float Level => _level;
    /// <summary>What it was opened with.</summary>
    public string Device => _device;

    /// <param name="device">A name from <see cref="AudioDevices.Microphones"/>, or empty for the system's default (also used when it is gone).</param>
    /// <param name="log">Called on the microphone's thread.</param>
    public Microphone(VoiceChatPrototype tuning, string device, Action<string> log)
    {
        _tuning = tuning;
        _device = device;
        _log = log;
        new Thread(Run) { IsBackground = true, Name = "Asswipe_Microphone", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public bool TryTake(out VoiceFrame frame) => _frames.TryDequeue(out frame);

    private void Run()
    {
        try
        {
            using var contexts = ALContext.GetApi(true);
            if (!contexts.TryGetExtension<Capture>(null, out var capture)) throw new InvalidOperationException("this sound driver can't record");
            Device* device = Open(capture, _device);
            if (device == null && _device.Length > 0)
            {
                _log($"Microphone '{_device}' can't be opened: using the default.");
                device = Open(capture, null);
            }
            if (device == null) throw new InvalidOperationException("none found");
            try
            {
                capture.CaptureStart(device);
                Listen(capture, device);
                capture.CaptureStop(device);
            }
            finally
            {
                capture.CaptureCloseDevice(device);
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            _log($"No microphone: {ex.Message}.");
        }
    }

    private static Device* Open(Capture capture, string? name) =>
        capture.CaptureOpenDevice(string.IsNullOrEmpty(name) ? null! : name, AudioFormat.SampleRate, BufferFormat.Mono16, VoiceFrame.Samples * DriverFrames);

    private void Listen(Capture capture, Device* device)
    {
        var encoder = new VoiceEncoder(_tuning);
        var pcm = new short[VoiceFrame.Samples];
        var samples = new float[VoiceFrame.Samples];
        int silent = 0;
        while (!_stop)
        {
            if (capture.GetAvailableSamples(device) < VoiceFrame.Samples)
            {
                if (++silent > SilentPolls) throw new InvalidOperationException("it stopped delivering sound");
                Thread.Sleep(PollMs);
                continue;
            }
            silent = 0;
            fixed (short* to = pcm) capture.CaptureSamples(device, to, VoiceFrame.Samples);
            for (int i = 0; i < pcm.Length; i++) samples[i] = pcm[i] / 32768f;
            _level = VoiceGate.LevelOf(samples);
            encoder.Volume = _volume;
            encoder.Process(samples, _pushToTalk ? _keyDown : null, Queue);
            _talking = encoder.Talking;
        }
    }

    private void Queue(VoiceFrame frame)
    {
        _frames.Enqueue(frame);
        // The game is stuck (loading): what it says now matters more than what was said then.
        while (_frames.Count > MaxWaiting) _frames.TryDequeue(out _);
    }

    public void Dispose() => _stop = true;
}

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
    /// <summary>A device that delivers nothing for this long has been unplugged.</summary>
    private const int SilentPolls = 3000 / PollMs;

    private readonly VoiceChatPrototype _tuning;
    private readonly string _device;
    private readonly Action<string> _log;
    private readonly ConcurrentQueue<VoiceFrame> _frames = new();
    private volatile bool _stop, _failed, _talking, _pushToTalk, _keyDown;

    /// <summary>There is no microphone, or it went away.</summary>
    public bool Failed => _failed;
    public bool Talking => _talking && !_failed;
    /// <summary>Only while <see cref="KeyDown"/>, instead of whenever there is speech.</summary>
    public bool PushToTalk { set => _pushToTalk = value; }
    public bool KeyDown { set => _keyDown = value; }

    /// <param name="device">A name from <see cref="Devices"/>, or empty for the system's default.</param>
    /// <param name="log">Called on the microphone's thread.</param>
    public Microphone(VoiceChatPrototype tuning, string device, Action<string> log)
    {
        _tuning = tuning;
        _device = device;
        _log = log;
        new Thread(Run) { IsBackground = true, Name = "Asswipe_Microphone", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public bool TryTake(out VoiceFrame frame) => _frames.TryDequeue(out frame);

    /// <summary>The names of the microphones there are.</summary>
    public static IReadOnlyList<string> Devices()
    {
        using var contexts = ALContext.GetApi(true);
        return contexts.TryGetExtension<CaptureEnumerationEnumeration>(null, out var names)
            ? names.GetStringList(Silk.NET.OpenAL.Extensions.EXT.Enumeration.GetCaptureContextStringList.CaptureDeviceSpecifiers).ToList() : [];
    }

    private void Run()
    {
        try
        {
            using var contexts = ALContext.GetApi(true);
            if (!contexts.TryGetExtension<Capture>(null, out var capture)) throw new InvalidOperationException("this sound driver can't record");
            Device* device = capture.CaptureOpenDevice(_device.Length > 0 ? _device : null!, AudioFormat.SampleRate, BufferFormat.Mono16, VoiceFrame.Samples * DriverFrames);
            if (device == null) throw new InvalidOperationException(_device.Length > 0 ? $"'{_device}' can't be opened" : "none found");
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

using Asswipe.Client.Audio.Mixing;
using Silk.NET.OpenAL;

namespace Asswipe.Client.Audio;

/// <summary>
/// Plays the mixer through a sound device. OpenAL only carries the finished stereo mix; the 3D is all in
/// <see cref="AudioMixer"/>. Everything runs on one thread of its own. Without a device it just never starts.
/// </summary>
public sealed unsafe class AudioOutput : IDisposable
{
    /// <summary>10.7 ms each, so about 43 ms from the mixer to the speaker.</summary>
    private const int BufferFrames = 512, BufferCount = 4;
    private const int PollMs = 3;

    private readonly AudioMixer _mixer;
    private readonly string _device;
    private readonly Action<string> _log;
    private readonly Thread _thread;
    private readonly float[] _mix = new float[BufferFrames * 2];
    private readonly short[] _pcm = new short[BufferFrames * 2];
    private volatile bool _stop, _running;

    /// <summary>A device is open and being fed.</summary>
    public bool Running => _running;

    /// <param name="device">A name from <see cref="AudioDevices.Outputs"/>, or empty for the system's default (also used when it is gone).</param>
    public AudioOutput(AudioMixer mixer, string device, Action<string> log)
    {
        _mixer = mixer;
        _device = device;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "Asswipe_Audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            using var contexts = ALContext.GetApi(true);
            using var al = AL.GetApi(true);
            Device* device = contexts.OpenDevice(_device);
            if (device == null && _device.Length > 0)
            {
                _log($"Speakers '{_device}' can't be opened: using the default.");
                device = contexts.OpenDevice(string.Empty);
            }
            if (device == null)
            {
                _log("No sound device: running silent.");
                return;
            }
            Silk.NET.OpenAL.Context* context = contexts.CreateContext(device, null);
            contexts.MakeContextCurrent(context);
            try
            {
                Feed(al);
            }
            finally
            {
                _running = false;
                contexts.MakeContextCurrent((Silk.NET.OpenAL.Context*)null);
                contexts.DestroyContext(context);
                contexts.CloseDevice(device);
            }
        }
        catch (Exception ex)
        {
            _running = false;
            _log($"Sound is off: {ex.Message}");
        }
    }

    private void Feed(AL al)
    {
        uint source = al.GenSource();
        // The mix is already placed around the listener: play it flat.
        al.SetSourceProperty(source, SourceBoolean.SourceRelative, true);
        uint[] buffers = al.GenBuffers(BufferCount);
        foreach (uint buffer in buffers) Queue(al, source, buffer);
        al.SourcePlay(source);
        if (al.GetError() is var error and not AudioError.NoError) throw new InvalidOperationException($"OpenAL says {error}");
        _running = true;

        uint* done = stackalloc uint[1];
        while (!_stop)
        {
            al.GetSourceProperty(source, GetSourceInteger.BuffersProcessed, out int processed);
            for (; processed > 0; processed--)
            {
                al.SourceUnqueueBuffers(source, 1, done);
                Queue(al, source, *done);
            }
            // It stops by itself if a hitch let it run dry.
            al.GetSourceProperty(source, GetSourceInteger.SourceState, out int state);
            if (state != (int)SourceState.Playing) al.SourcePlay(source);
            Thread.Sleep(PollMs);
        }
        al.SourceStop(source);
        al.DeleteSource(source);
        al.DeleteBuffers(buffers);
    }

    private void Queue(AL al, uint source, uint buffer)
    {
        _mixer.Render(_mix);
        for (int i = 0; i < _mix.Length; i++) _pcm[i] = (short)(Math.Clamp(_mix[i], -1f, 1f) * short.MaxValue);
        al.BufferData(buffer, BufferFormat.Stereo16, _pcm, AudioFormat.SampleRate);
        al.SourceQueueBuffers(source, 1, &buffer);
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(1000);
    }
}

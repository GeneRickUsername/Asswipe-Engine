using System.Collections.Concurrent;
using NVorbis;

namespace Asswipe.Client.Audio;

/// <summary>Recordings by path, each read once. A missing or broken file is reported once and stays silent.</summary>
public sealed class ClipLibrary
{
    private readonly ConcurrentDictionary<string, Lazy<AudioClip?>> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _warn;

    public ClipLibrary(Action<string> warn) => _warn = warn;

    /// <summary>The clip, read now if it hasn't been.</summary>
    public AudioClip? Get(string path) => _clips.GetOrAdd(path, p => new Lazy<AudioClip?>(() => Load(p))).Value;

    /// <summary>Reads files in the background, so the first shot doesn't stutter.</summary>
    public void Preload(IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > 0) Task.Run(() => { foreach (var path in list) Get(path); });
    }

    private AudioClip? Load(string path)
    {
        try
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".wav" => WavReader.Read(File.ReadAllBytes(path)),
                ".ogg" => ReadOgg(path),
                _ => throw new InvalidDataException("only .wav and .ogg are supported"),
            };
        }
        catch (Exception ex)
        {
            _warn($"Sound file '{path}' can't be played: {ex.Message}");
            return null;
        }
    }

    private static AudioClip ReadOgg(string path)
    {
        using var reader = new VorbisReader(path);
        var samples = new List<float>();
        var buffer = new float[reader.Channels * reader.SampleRate / 4];
        int read;
        while ((read = reader.ReadSamples(buffer, 0, buffer.Length)) > 0) samples.AddRange(buffer.AsSpan(0, read));
        return AudioClip.FromInterleaved(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(samples), reader.Channels, reader.SampleRate);
    }
}

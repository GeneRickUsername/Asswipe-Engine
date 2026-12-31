namespace Asswipe.Client.Audio;

/// <summary>A recording in memory, mixed down to mono: where a sound sits left to right is up to the world, not the file.</summary>
public sealed class AudioClip
{
    public float[] Samples { get; }
    public int SampleRate { get; }

    public AudioClip(float[] samples, int sampleRate)
    {
        Samples = samples;
        SampleRate = sampleRate;
    }

    /// <summary>Averages interleaved channels.</summary>
    public static AudioClip FromInterleaved(ReadOnlySpan<float> samples, int channels, int sampleRate)
    {
        var mono = new float[samples.Length / channels];
        for (int i = 0; i < mono.Length; i++)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++) sum += samples[i * channels + c];
            mono[i] = sum / channels;
        }
        return new AudioClip(mono, sampleRate);
    }
}

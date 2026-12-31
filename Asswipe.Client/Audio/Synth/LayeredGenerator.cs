namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays several generators as one sound, each from its own start time.</summary>
public sealed class LayeredGenerator : ISoundGenerator
{
    private readonly List<(ISoundGenerator Source, int Wait)> _layers;

    /// <param name="layers">Each with the seconds to wait before it starts.</param>
    public LayeredGenerator(IEnumerable<(ISoundGenerator Source, float Delay)> layers) =>
        _layers = layers.Select(l => (l.Source, (int)(MathF.Max(0f, l.Delay) * AudioFormat.SampleRate))).ToList();

    public bool Render(Span<float> output)
    {
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var (source, wait) = _layers[i];
            int skip = Math.Min(wait, output.Length);
            if (skip > 0) _layers[i] = (source, wait - skip);
            if (skip < output.Length && !source.Render(output[skip..])) _layers.RemoveAt(i);
        }
        return _layers.Count > 0;
    }
}

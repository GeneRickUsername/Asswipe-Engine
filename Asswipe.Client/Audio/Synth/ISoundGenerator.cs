namespace Asswipe.Client.Audio.Synth;

/// <summary>Something that makes a mono signal as it goes: a recording or a synthesiser. Runs on the audio thread.</summary>
public interface ISoundGenerator
{
    /// <summary>Adds its next samples to <paramref name="output"/>. Returns false once it has nothing more to give.</summary>
    bool Render(Span<float> output);
}

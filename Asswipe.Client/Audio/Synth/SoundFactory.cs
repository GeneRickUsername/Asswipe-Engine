using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Builds the signal of a <see cref="SoundPrototype"/>: a fresh, slightly different take each time.</summary>
public sealed class SoundFactory
{
    private readonly ClipLibrary _clips;
    private readonly Random _random;

    public SoundFactory(ClipLibrary clips, int? seed = null)
    {
        _clips = clips;
        _random = seed is { } s ? new Random(s) : new Random();
    }

    /// <summary>Null when the sound has nothing to play (no layers, or all its files are missing).</summary>
    public ISoundGenerator? Build(SoundPrototype sound, float volume = 1f, float pitch = 1f)
    {
        float Vary(float share) => 1f + share * (_random.NextSingle() * 2f - 1f);
        volume *= sound.Volume * Vary(sound.VolumeVariance);
        pitch *= Vary(sound.PitchVariance);
        var layers = new List<(ISoundGenerator, float)>();
        foreach (var layer in sound.Layers)
            if (BuildLayer(layer, volume * layer.Gain, pitch, sound.Loop) is { } generator) layers.Add((generator, layer.Delay));
        return layers.Count > 0 ? new LayeredGenerator(layers) : null;
    }

    /// <summary>Each layer gets a random stream of its own: they run on the audio thread, this one doesn't.</summary>
    private Random Fork() => new(_random.Next());

    private ISoundGenerator? BuildLayer(SoundLayer layer, float gain, float pitch, bool loop) => layer switch
    {
        FileLayer file => file.Files.Count > 0 && _clips.Get(file.Files[_random.Next(file.Files.Count)]) is { } clip
            ? new ClipGenerator(clip, gain, pitch * file.Pitch, loop) : null,
        ToneLayer tone => new ToneGenerator(tone, gain, pitch, loop),
        NoiseLayer noise => new NoiseGenerator(noise, gain, pitch, loop, Fork()),
        GrainLayer grain => new GrainGenerator(grain, gain, pitch, loop, Fork()),
        CrunchLayer crunch => new CrunchGenerator(crunch, gain, pitch, loop, Fork()),
        ModalLayer modal => new ModalGenerator(modal, gain, pitch, Fork()),
        _ => null,
    };
}

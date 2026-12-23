using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>
/// A sound (<c>- type: sound</c>): one or more <see cref="SoundLayer"/>s started together, each a recording or a synthesised
/// voice, so the two can be mixed freely. How it is heard (distance, walls, echoes) comes from the world, not from here.
/// </summary>
public sealed class SoundPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<SoundLayer> Layers = new();

    /// <summary>Loudness at <see cref="ReferenceDistance"/>.</summary>
    public float Volume = 1f;
    /// <summary>Each play shifts the pitch and the volume by up to this share, so repeats don't sound stamped out.</summary>
    public float PitchVariance;
    public float VolumeVariance;

    /// <summary>Metres at which the sound is heard at <see cref="Volume"/>; it falls off as 1/distance past it. Bigger = louder source.</summary>
    public float ReferenceDistance = 1f;
    /// <summary>Metres past which it isn't played at all.</summary>
    public float MaxDistance = 60f;
    /// <summary>Keeps going until stopped (machine hums, fire). Only meant for a SoundEmitter.</summary>
    public bool Loop;
    /// <summary>When every voice is busy the least important, quietest sound gives way.</summary>
    public float Priority = 1f;
    /// <summary>Seconds before the same sound may start again at the same spot (a body tumbling reports many impacts).</summary>
    public float MinInterval = 0.03f;
}

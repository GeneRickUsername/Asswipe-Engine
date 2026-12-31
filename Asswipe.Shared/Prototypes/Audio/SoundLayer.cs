using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>One part of a <see cref="SoundPrototype"/>; the <c>type</c> key picks which: FileLayer, ToneLayer, NoiseLayer, ModalLayer, GrainLayer or CrunchLayer.</summary>
[YamlPolymorphic]
public abstract class SoundLayer
{
    public float Gain = 1f;
    /// <summary>Seconds after the sound starts.</summary>
    public float Delay;
}

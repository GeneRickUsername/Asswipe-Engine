using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Holds which sound goes with what (<see cref="SoundCuesPrototype"/>) for the systems that make them.</summary>
public sealed class SoundCueSystem : EntitySystem
{
    private SoundCuesPrototype? _cues;
    /// <summary>The default cues; all silent when the file is missing.</summary>
    public SoundCuesPrototype Cues => _cues ??= Proto.TryIndex<SoundCuesPrototype>(SoundCuesPrototype.DefaultId) ?? new SoundCuesPrototype();

    /// <summary>Volume for something of <paramref name="strength"/>, from <paramref name="least"/> up to 1 at <paramref name="full"/>.</summary>
    public static float VolumeOf(float strength, float full, float least) =>
        least + (1f - least) * Math.Clamp(strength / MathF.Max(full, 1e-3f), 0f, 1f);
}

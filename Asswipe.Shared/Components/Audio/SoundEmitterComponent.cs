using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Audio;

/// <summary>Plays a looping sound from the entity while enabled (<c>- type: SoundEmitter</c>).</summary>
public struct SoundEmitterComponent : IComponent
{
    public ProtoId<SoundPrototype> Sound;
    public float Volume;
    public float Pitch;
    public bool Enabled;
    /// <summary>Metres above the entity's origin.</summary>
    public float Height;

    public SoundEmitterComponent() { Volume = 1f; Pitch = 1f; Enabled = true; }
}

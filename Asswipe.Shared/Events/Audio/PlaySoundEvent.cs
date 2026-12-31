using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Events.Audio;

/// <summary>Raise on an entity to play a sound from it; the sound follows it. Only clients listen.</summary>
public record struct PlaySoundEvent(ProtoId<SoundPrototype> Sound, float Volume = 1f, float Pitch = 1f);

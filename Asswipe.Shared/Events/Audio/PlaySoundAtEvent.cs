using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Audio;

/// <summary>Broadcast to play a sound at a spot in the world. Only clients listen.</summary>
public record struct PlaySoundAtEvent(ProtoId<SoundPrototype> Sound, Vector3D<double> Position, float Volume = 1f, float Pitch = 1f);

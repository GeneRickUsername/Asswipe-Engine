using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Audio;

/// <summary>What this entity's collider is made of, for sound (<c>- type: AcousticSurface</c>). Without it the surface is guessed from its look or map tag.</summary>
public struct AcousticSurfaceComponent : IComponent
{
    public ProtoId<AcousticMaterialPrototype> Material;
}

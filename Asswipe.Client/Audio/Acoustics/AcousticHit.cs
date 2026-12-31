using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>Where a sound ray met a surface, and what the surface is made of.</summary>
public struct AcousticHit
{
    public float Distance;
    /// <summary>Unit, facing the ray's origin.</summary>
    public Vector3 Normal;
    public AcousticMaterialPrototype Material;
    /// <summary>The same for two hits on one object; -1 when it is nobody's (terrain).</summary>
    public int Surface;
}

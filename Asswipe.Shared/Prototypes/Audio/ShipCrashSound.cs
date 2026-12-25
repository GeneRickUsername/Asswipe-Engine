using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>What a ship hitting something sounds like, from a speed on.</summary>
public sealed class ShipCrashSound
{
    /// <summary>The slowest crash (m/s) that sounds like this.</summary>
    public float From;
    /// <summary>Heard through the air where it hit.</summary>
    public ProtoId<SoundPrototype> Outside;
    /// <summary>Heard aboard, through the hull.</summary>
    public ProtoId<SoundPrototype> Aboard;
}

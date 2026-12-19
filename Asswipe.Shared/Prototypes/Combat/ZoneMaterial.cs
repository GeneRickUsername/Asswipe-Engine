using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What a zone is made of (what a clash does to it, see <see cref="Asswipe.Shared.Combat.ClashMath"/>).</summary>
public enum ZoneMaterial : byte
{
    Steel = 0,
    Wood,
    Flesh,
    Chitin,
    Plate,
}


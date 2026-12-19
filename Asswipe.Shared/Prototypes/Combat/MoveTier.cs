using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public enum MoveTier : byte
{
    /// <summary>A starter when it is a <see cref="AttackDefinition.Start"/> move, else a chain attack.</summary>
    Auto = 0,
    Starter,
    Variation,
    Chain
}


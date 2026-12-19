using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>Which way a block turns a parried blow's weapon off its line.</summary>
public enum ParryDeflect : byte
{
    /// <summary>Out to the side of the blocking limb.</summary>
    Aside = 0,
    /// <summary>Lifted up and over.</summary>
    Up,
    /// <summary>Pressed down.</summary>
    Down,
    /// <summary>Wound round: to the block's side and a little back toward the attacker.</summary>
    Around,
}


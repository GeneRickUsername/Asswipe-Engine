using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One hitting part of a weapon: a point (<see cref="To"/> empty: a sphere at socket <see cref="From"/>) or an edge/shaft
/// (a capsule between sockets <see cref="From"/> and <see cref="To"/>). It also parries: the same shapes that cut catch.
/// </summary>
public sealed class WeaponHitShape
{
    public string Name = "Edge";
    /// <summary>Socket the shape starts at (by name).</summary>
    public string From = string.Empty;
    /// <summary>Socket it ends at; empty = a point shape.</summary>
    public string To = string.Empty;
    /// <summary>Radius (m).</summary>
    public float Radius = 0.03f;
    /// <summary>Damage type of a hit by this part (cut, pierce, bludgeon).</summary>
    public Asswipe.Shared.Combat.DamageType Damage = Asswipe.Shared.Combat.DamageType.Blade;
    /// <summary>The kind of wound the shape leaves (crushing, piercing, hacking); empty = the one its <see cref="Damage"/> type leaves.</summary>
    public Asswipe.Shared.Combat.WoundKind? Wound;

    /// <summary>The wound this shape leaves.</summary>
    public Asswipe.Shared.Combat.WoundKind WoundOrDefault => Wound ?? Damage switch
    {
        Asswipe.Shared.Combat.DamageType.Ballistic or Asswipe.Shared.Combat.DamageType.Arrow => Asswipe.Shared.Combat.WoundKind.Piercing,
        Asswipe.Shared.Combat.DamageType.Blade => Asswipe.Shared.Combat.WoundKind.Hacking,
        _ => Asswipe.Shared.Combat.WoundKind.Crushing,
    };

    /// <summary>The damage model (armor penetration) that stands for a wound kind.</summary>
    public static Asswipe.Shared.Combat.DamageType DamageOf(Asswipe.Shared.Combat.WoundKind w) => w switch
    {
        Asswipe.Shared.Combat.WoundKind.Piercing => Asswipe.Shared.Combat.DamageType.Arrow,
        Asswipe.Shared.Combat.WoundKind.Hacking => Asswipe.Shared.Combat.DamageType.Blade,
        _ => Asswipe.Shared.Combat.DamageType.Blunt,
    };

    public bool IsPoint => string.IsNullOrEmpty(To);
}


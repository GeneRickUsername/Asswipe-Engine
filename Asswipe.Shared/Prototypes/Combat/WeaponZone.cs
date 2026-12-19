using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>A zone of a weapon: where on it contact happens (in the weapon's frame, along its length) and what it does.</summary>
public sealed class WeaponZone
{
    public string Name = string.Empty;
    public ZoneKind Kind = ZoneKind.Edge;
    public ZoneMaterial Material = ZoneMaterial.Steel;
    /// <summary>The zone's ends along the weapon (m from the hand); a point has only <see cref="From"/>.</summary>
    public System.Numerics.Vector3 From, To;
}


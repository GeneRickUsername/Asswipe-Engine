using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>The melee data a weapon definition authors: what its hits are made of and how they swing.</summary>
public sealed class WeaponMelee
{
    /// <summary>Damage type of its hits when a hit shape names none.</summary>
    public Asswipe.Shared.Combat.DamageType DamageType = Asswipe.Shared.Combat.DamageType.Blade;
    public float MassKg = 1.5f;
    public float SwingSpeed = 12f;
    public float DamageMultiplier = 1f;
    public float Sharpness;
    public float Reach = 1.3f;
    /// <summary>The socket pair: which kind of socket its blows make contact with, and which its thrusts do.</summary>
    public List<ZoneKind> SocketPair = new();
}


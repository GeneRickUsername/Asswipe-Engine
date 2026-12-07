using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public enum WeaponKind : byte
{
    Unarmed = 0,
    Blade,
    Blunt,
    Shield,
    Firearm,
    Bow,
    Throwable
}

/// <summary>
/// A weapon as the combat layer sees it (<c>- type: combatWeapon</c>): how it swings, what it throws, how it guards, and
/// for guns and bows which <see cref="AmmoPrototype"/> it fires. Every hit it makes goes through the shared
/// <see cref="DamageModel"/>, and its guard (or shield) is resolved through the same model when it is hit.
/// </summary>
public sealed class CombatWeaponPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public WeaponKind Kind = WeaponKind.Blade;

    /// <summary>Damage type of its melee hits (Blade, Blunt or Unarmed).</summary>
    public DamageType DamageType = DamageType.Blade;
    /// <summary>Effective striking mass (weapon plus arm) in kg.</summary>
    public float MassKg = 1.5f;
    /// <summary>Speed of the striking part at the moment of contact (m/s).</summary>
    public float SwingSpeed = 12f;
    public float BaseDamage = 30f;
    public float Sharpness = 0f;
    /// <summary>Reach from the chest (m).</summary>
    public float Reach = 1.3f;
    /// <summary>Needs both hands (bows, rifles, big hammers): the offhand shield is slung and does not guard.</summary>
    public bool TwoHanded;
    /// <summary>Seconds to put away the previous weapon and draw this one.</summary>
    public float DrawTime = 0.35f;

    /// <summary>The light-attack combo, in order. Pressing attack during a chain window plays the next one.</summary>
    public List<AttackDefinition> Combo = new();
    /// <summary>Optional heavy attack (slower, more momentum, can break guards).</summary>
    public AttackDefinition? Heavy;

    /// <summary>Can be thrown (knives, axes, rocks, and any blade as a desperation throw). Throwing empties the slot.</summary>
    public bool Throwable;
    /// <summary>Release speed when thrown (m/s).</summary>
    public float ThrowSpeed = 16f;
    /// <summary>Copies carried for stackable throwables (throwing knives); 0 = the weapon itself.</summary>
    public int Count = 0;

    /// <summary>Guns and bows: round fired.</summary>
    public ProtoId<AmmoPrototype> Ammo = default;
    /// <summary>Optional firearm data (magazine, fire modes) shared with the weapon editor.</summary>
    public ProtoId<RangedWeaponPrototype> Ranged = default;
    public int MagazineSize = 0;
    public float FireInterval = 0.25f;
    public float ReloadTime = 1.4f;
    /// <summary>Bows: seconds of draw for full arrow speed (released early = slower arrow).</summary>
    public float DrawSeconds = 0.6f;

    /// <summary>Guard arc (degrees, total) in front of the character this weapon (or shield) can block.</summary>
    public float GuardArcDegrees = 100f;
    /// <summary>Share of a blocked melee hit's damage the guard absorbs (0..1).</summary>
    public float GuardAbsorb = 0.6f;
    /// <summary>Largest impulse (N*s) the guard holds; above it the guard breaks and the defender staggers.</summary>
    public float GuardStrength = 30f;
    /// <summary>Seconds after raising the guard in which a hit is parried (deflected back into the attacker).</summary>
    public float ParryWindow = 0.15f;
    /// <summary>Shield layers, outermost first: blocked bullets, arrows and blades are resolved against these first.</summary>
    public List<ArmorLayerDefinition> ShieldLayers = new();

    public bool IsRanged => Kind is WeaponKind.Firearm or WeaponKind.Bow;
}

public enum AttackHeight : byte
{
    Mid = 0,
    High,
    Low
}

public sealed class AttackDefinition
{
    public string Name = "Attack";
    public float Windup = 0.12f;
    public float Active = 0.1f;
    public float Recovery = 0.25f;
    /// <summary>Multiplies the weapon's swing speed (momentum and energy).</summary>
    public float SpeedScale = 1f;
    public float DamageScale = 1f;
    public AttackHeight Height = AttackHeight.Mid;
    /// <summary>Lunge distance during the active window (m).</summary>
    public float Lunge = 0.2f;
}

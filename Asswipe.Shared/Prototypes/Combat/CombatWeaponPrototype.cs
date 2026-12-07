using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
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

    /// <summary>
    /// The limb that lands the blow. During the active window the hit sweep follows this limb (from its shoulder or hip
    /// out to its hand or foot, plus the weapon's length past the hand) instead of a straight cast in front of the chest.
    /// </summary>
    public AttackLimb Limb = AttackLimb.HandR;

    /// <summary>Arm, spine and head override (bones above the hips). Leave out to keep the locomotion's upper body.</summary>
    public AttackPoseOverride? Upper;
    /// <summary>Leg override (thighs, shins, feet). Leave out to keep the locomotion's legs, so the attack can be thrown on the move.</summary>
    public AttackPoseOverride? Lower;
}

/// <summary>The limb an attack strikes with.</summary>
public enum AttackLimb : byte
{
    HandR = 0,
    HandL,
    FootR,
    FootL,
}

/// <summary>
/// One body half of an attack's animation: a windup pose blended in over the windup, a strike pose snapped to over the
/// active window (overshooting by <see cref="Overshoot"/> for follow-through), and both eased out over the recovery.
/// Poses are <see cref="PosePrototype"/> assets (Assets/Prototypes/Poses), so they can be re-authored in the Animation Editor.
/// </summary>
public sealed class AttackPoseOverride
{
    public ProtoId<PosePrototype> Windup = default;
    public ProtoId<PosePrototype> Strike = default;
    /// <summary>Follow-through past the strike pose at the end of the active window (0 = none, 0.2 = 20%).</summary>
    public float Overshoot = 0.15f;
    /// <summary>Overall weight of this half's override (lets a light jab only partly override the walk's arms).</summary>
    public float Weight = 1f;
}

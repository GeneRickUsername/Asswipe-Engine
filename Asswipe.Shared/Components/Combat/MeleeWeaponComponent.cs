namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The melee function of a weapon (<c>- type: MeleeWeapon</c>): how it swings, its reach, guard, zones and pose graph. The
/// fields are read by the prototype loader and registered with the weapon's <see cref="CombatWeaponComponent"/> data. A
/// ranged weapon carries this too when it can be swung (a pistol whip, a bow bash).
/// </summary>
public struct MeleeWeaponComponent : IComponent { }



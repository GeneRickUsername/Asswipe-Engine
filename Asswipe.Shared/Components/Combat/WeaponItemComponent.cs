namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Marks an item entity as a weapon (<c>- type: WeaponItem</c>): <see cref="Weapon"/> is the combat weapon prototype
/// (moves, damage, sockets) it fights with. A kit slot holding such an entity puts that weapon in the carrier's loadout.
/// </summary>
public struct WeaponItemComponent : IComponent
{
    public string Weapon;

    public WeaponItemComponent() { Weapon = string.Empty; }
}

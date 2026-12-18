namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Marks an entity as a combat weapon (<c>- type: CombatWeapon</c>). The component's own fields are the weapon's combat data
/// (every field of a <c>combatWeapon</c> document: kind, damage, reach, moves, zones, pose graph...); the prototype loader
/// registers them as the combat weapon <see cref="Id"/>, so the combat systems read the data from the weapon entity's
/// blueprint. <see cref="Id"/> defaults to the entity prototype's id.
/// </summary>
public struct CombatWeaponComponent : IComponent
{
    public string Id;

    public CombatWeaponComponent() { Id = string.Empty; }
}

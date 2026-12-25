using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Events.Hands;

/// <summary>
/// A socket of the weapon that is up to the eyes was clicked. Raised on what the other hand holds, or on the weapon when that hand is empty.
/// </summary>
public record struct WeaponSocketClickedEvent(Entity Actor, Entity Weapon, WeaponSocketDefinition Socket, bool Handled = false);

using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised on the attacker when its weapon or arm meets the defender's, before either is knocked away. A handler that sets
/// <see cref="Bound"/> keeps the two in contact, and no recoil is applied.
/// </summary>
/// <param name="AttackerLeft">The attacker's side in contact.</param>
/// <param name="AttackerArmed">It is the weapon that touches, not the arm.</param>
/// <param name="Separation">How fast the contact would throw the two apart (m/s).</param>
public record struct SurfacesMetEvent(Entity Defender, bool AttackerLeft, bool AttackerArmed, bool DefenderLeft, bool DefenderArmed,
    float Separation, bool Bound = false);

/// <summary>Raised on both fighters when they bind.</summary>
public record struct BindStartedEvent(Entity Opponent);

/// <summary>Raised on both fighters when their bind ends. <paramref name="Winner"/> is Null when nobody won it.</summary>
public record struct BindEndedEvent(Entity Opponent, Entity Winner, BindEnd How);

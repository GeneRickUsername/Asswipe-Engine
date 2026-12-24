using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Events.Combat;

/// <summary>Raised on a fighter whose guard was lost. GuardRecoverySystem puts it out of guard unless cancelled.</summary>
public record struct OutOfGuardEvent(OutOfGuardCause Cause, Entity Opponent, bool Cancelled = false);

/// <summary>Raised on a fighter that was out of guard, once it is back in a valid one.</summary>
public record struct GuardRecoveredEvent(OutOfGuardCause Cause);

/// <summary>Asked of a fighter that stands in its guard pose: cancelled when something keeps it from being a valid guard.</summary>
public record struct GuardCheckEvent(bool Cancelled = false);

/// <summary>Asked of a fighter: cancelled when the limb (the body's own, not the mirrored one) is taken and can't strike or block.</summary>
public record struct LimbCheckEvent(AttackLimb Limb, bool Cancelled = false);

/// <summary>Raised on the attacker as a strike goes out.</summary>
public record struct StrikeStartedEvent;

/// <summary>Raised on the attacker when its strike meets a body, a limb or a weapon.</summary>
public record struct StrikeConnectedEvent(Entity Target);

/// <summary>Raised on a fighter that pulled its strike back to the guard.</summary>
public record struct FeintedEvent(Entity Target);

/// <summary>Raised on the attacker when its strike has run its whole course without a guard stopping it.</summary>
public record struct StrikeFinishedEvent(Entity Target);

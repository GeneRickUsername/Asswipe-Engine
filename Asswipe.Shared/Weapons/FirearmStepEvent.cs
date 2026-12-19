using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Weapons;

/// <summary>Raised when a handling step starts and when it completes (visuals, sounds, tests).</summary>
public record struct FirearmStepEvent(Entity Owner, FirearmStep Step, bool Completed);


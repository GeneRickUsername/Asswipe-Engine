using Asswipe.Shared.Data.Body;

namespace Asswipe.Shared.Events.Body;

/// <summary>Raised on a body when a wound that had stopped bleeding opens again.</summary>
/// <param name="Share">What it bleeds, against when it was new.</param>
public record struct WoundReopenedEvent(Wound Wound, float Share);

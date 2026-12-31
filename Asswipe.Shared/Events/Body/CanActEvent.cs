namespace Asswipe.Shared.Events.Body;

/// <summary>
/// Raised on a body to ask whether it can act: move, fight, use its hands, handle gear. Whatever stops it (pain,
/// unconsciousness, death) cancels it.
/// </summary>
public record struct CanActEvent(ActKind Kind = ActKind.Any, bool Cancelled = false);

/// <summary>What is being asked about, for hooks that stop only some things. A hook that stops everything ignores it.</summary>
public enum ActKind
{
    Any,
    /// <summary>Blocking and parrying.</summary>
    Guard,
    PullTrigger,
}

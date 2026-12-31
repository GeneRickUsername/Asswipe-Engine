namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Move-map picking (authored in the entity prototype, <c>- type: MoveMapConfig</c>): the recovery share after which a
/// queued press starts the next move, and the scores a candidate move is ranked by. The values written here are the
/// fallbacks when a prototype leaves a field out; MoveMapSystem reads everything from the component.
/// </summary>
public struct MoveMapConfigComponent : IComponent
{
    /// <summary>Share of a move's recovery after which a press queued during it starts the next move.</summary>
    public const float DefaultLinkPoint = 0.45f;
    public float LinkPoint = DefaultLinkPoint;
    /// <summary>Ranking scores: a kick at a downed body, a move in its range window, a matching direction, any direction.</summary>
    public float DownKickScore = 20f, RangeScore = 10f, DirectionScore = 3f, AnyDirectionScore = 1f;
    /// <summary>Penalty for a range move pressed outside its window.</summary>
    public float OutOfWindowPenalty = 0.5f;
    /// <summary>Share of a move's active window the attack signal's ETA includes, and the least action rate used.</summary>
    public float SignalStrikeShare = 0.75f, MinRate = 0.1f;

    public MoveMapConfigComponent() { }
}

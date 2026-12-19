namespace Asswipe.Shared.Prototypes.Combat;

public enum MoveKind : byte
{
    Strike = 0,
    /// <summary>Takes hold of the opponent at <see cref="AttackDefinition.Socket"/>.</summary>
    Grip,
    /// <summary>Breaks every grip and pushes both apart, back to striking range.</summary>
    Shove,
    /// <summary>Pulls or trips across the opponent's stance (needs a grip; a sweep at the legs does not).</summary>
    Trip
}


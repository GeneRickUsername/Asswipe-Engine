using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Events.Roll;

/// <summary>
/// Raised on <see cref="Roller"/> before it rolls, holding the rule's default die and modifier. Handlers change
/// <see cref="Die"/>, <see cref="Modifier"/> or <see cref="Bonus"/> (a condition, a combat art). Directed handlers run first,
/// where the conditions set their dice, then broadcast handlers (filter on <see cref="Roller"/>), which see the result and
/// have the last word. Handlers must give the same answer on the client and the server.
/// </summary>
public record struct RollEvent(Entity Roller, Entity Other, RollKind Kind, Die Die, int Modifier, int Bonus, string? Subject)
{
    /// <summary>What the dice must show to crit (one less is a near crit): the original die's top face.</summary>
    public int CritOn { get; set; } = Die.Sides;
    public readonly DiceRoll Dice => new(Die, Modifier, Bonus, CritOn);
}

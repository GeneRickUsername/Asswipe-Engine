namespace Asswipe.Shared.Prototypes.Combat;

public enum MoveTier : byte
{
    /// <summary>A starter when it is a <see cref="AttackDefinition.Start"/> move, else a chain attack.</summary>
    Auto = 0,
    Starter,
    Variation,
    Chain
}


namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>The direction held when a move is picked (relative to the character: forward is the way it faces).</summary>
public enum MoveDirection : byte
{
    Any = 0,
    Neutral,
    Forward,
    Back,
    Left,
    Right,
    /// <summary>Left or right.</summary>
    Side,
}


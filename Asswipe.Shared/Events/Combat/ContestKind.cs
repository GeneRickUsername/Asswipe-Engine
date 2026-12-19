namespace Asswipe.Shared.Events.Combat;

/// <summary>What a contest roll is made of: an ability score (strength against strength, the pain line) or a trained skill.</summary>
public enum ContestKind : byte
{
    /// <summary>Rolled on attributes (dark green number).</summary>
    Attribute = 0,
    /// <summary>Rolled on skills (dark blue number).</summary>
    Skill = 1,
}


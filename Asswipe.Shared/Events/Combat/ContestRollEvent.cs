namespace Asswipe.Shared.Events.Combat;

/// <summary>What a contest roll is made of: an ability score (strength against strength, the pain line) or a trained skill.</summary>
public enum ContestKind : byte
{
    /// <summary>Rolled on attributes (dark green number).</summary>
    Attribute = 0,
    /// <summary>Rolled on skills (dark blue number).</summary>
    Skill = 1,
}

/// <summary>
/// Raised when a contest is rolled so the floating numbers can show it. <see cref="Second"/> set means the fighters are opposed
/// and the number floats between the two (<see cref="FirstValue"/> against <see cref="SecondValue"/>, both already modified);
/// <see cref="Second"/> null means the roll is on <see cref="First"/> alone (a roll against a line).
/// </summary>
public struct ContestRollEvent
{
    public ContestKind Kind;
    public Entity First;
    public Entity Second;
    public float FirstValue;
    public float SecondValue;
    /// <summary>The second value is hidden from whoever sees the popup (it shows "??"): a pickpocket's roll against the owner's unseen observation.</summary>
    public bool HideSecond;
}

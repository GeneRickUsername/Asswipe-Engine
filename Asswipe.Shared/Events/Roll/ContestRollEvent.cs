namespace Asswipe.Shared.Events.Roll;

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
    /// <summary>Suppress the entire popup on the defending character's client.</summary>
    public bool HideFromDefender;
}


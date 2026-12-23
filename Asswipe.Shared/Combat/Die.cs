namespace Asswipe.Shared.Combat;

/// <summary>
/// A penetrating die. <paramref name="ExtraSides"/> is the die its penetration rolls; 0 keeps the usual chain
/// (<see cref="RollSystem.ExtraSidesOf"/>).
/// </summary>
public readonly record struct Die(int Sides, int ExtraSides = 0)
{
    public static readonly Die D10 = new(10), D12 = new(12), D20 = new(20), D100 = new(100), D1000 = new(1000);
    /// <summary>The pain and oxygen die: a d20 with d6 penetration.</summary>
    public static readonly Die Pain = new(20, 6);
}

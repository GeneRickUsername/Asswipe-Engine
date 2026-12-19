namespace Asswipe.Shared.Combat;

/// <summary>What a hit's pain check came to: the state, how long it lasts, and the numbers behind it (tests, debug).</summary>
public readonly record struct PainResult(PainOutcome Outcome, float Seconds, float Roll, float Line, bool Penetrated);


namespace Asswipe.Shared.Combat;

/// <summary>What cost a fighter its guard.</summary>
public enum OutOfGuardCause : byte
{
    None,
    MissedStrike,
    /// <summary>It blocked the blow, but the blow knocked its guard aside.</summary>
    Displaced,
    Parried,
    GuardBroken,
    BindLost,
    MissedGrab,
}

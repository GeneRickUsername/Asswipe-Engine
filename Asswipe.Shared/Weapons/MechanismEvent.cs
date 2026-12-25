namespace Asswipe.Shared.Weapons;

/// <summary>Something a gun's action did while it moved.</summary>
public enum MechanismEvent : byte
{
    /// <summary>The primer went.</summary>
    Fired = 0,
    /// <summary>The hammer fell on nothing.</summary>
    Click,
    /// <summary>A spent case, or a live round, left through the ejection port.</summary>
    CaseOut,
    RoundOut,
    /// <summary>A round went into the chamber.</summary>
    Fed,
}

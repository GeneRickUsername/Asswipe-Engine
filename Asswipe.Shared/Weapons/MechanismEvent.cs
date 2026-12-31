using Arch.Core;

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
    /// <summary>The bolt/slide bottomed out against the rear buffer.</summary>
    BoltBack,
    /// <summary>The bolt/slide slammed forward into battery.</summary>
    BoltClosed,
    /// <summary>The bolt/slide caught on the empty-magazine hold-open latch.</summary>
    BoltLocked,
    /// <summary>The hammer/striker latched onto its sear.</summary>
    HammerCocked,
    /// <summary>The trigger reset onto the disconnector on release.</summary>
    TriggerReset,
    /// <summary>A physical malfunction wedged the action.</summary>
    Jammed,
    /// <summary>A malfunction was cleared by racking/ejecting.</summary>
    JamCleared,
}

/// <summary>Published when a firearm's 1D mechanism produces a secondary mechanical sound cue with impact speed &amp; mass.</summary>
public readonly record struct MechanismSoundEvent(Entity Shooter, MechanismEvent Kind, float Speed = 1.5f, float Mass = 0.25f);

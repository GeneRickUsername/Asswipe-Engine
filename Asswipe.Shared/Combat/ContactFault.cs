using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Why a reported contact was rejected (<see cref="ContactAudit.Check"/>).</summary>
public enum ContactFault : byte
{
    None = 0,
    /// <summary>A number is not finite, or outside what the maths can give.</summary>
    Malformed,
    /// <summary>Quality and the parried flag disagree.</summary>
    Verdict,
    /// <summary>Closing speed or mass beyond what the weapon (and its wielder) can bring.</summary>
    Speed,
    /// <summary>The impulse is not what the masses, the speed and the quality make.</summary>
    Impulse,
    /// <summary>The knock displaces the tip further than the parry ever may.</summary>
    Peak,
}


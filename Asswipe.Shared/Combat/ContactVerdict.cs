using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>What the ledger made of one report.</summary>
public enum ContactVerdict : byte
{
    /// <summary>Plausible, and no second report yet to compare with.</summary>
    Pending = 0,
    /// <summary>Plausible and the other side's report agrees.</summary>
    Agreed,
    /// <summary>The numbers are impossible for the weapons (<see cref="ContactFault"/>).</summary>
    Implausible,
    /// <summary>The other side reported it differently.</summary>
    Disagreed,
}


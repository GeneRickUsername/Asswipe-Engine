using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>What each side of a clash hurts (<see cref="ClashMath.Resolve"/>): damage (in damage units, before armor) to flesh,
/// and wear to the zones that are not flesh (reported only: items are indestructible for now).</summary>
public struct ClashResult
{
    public float AttackerCut, AttackerBlunt, DefenderCut, DefenderBlunt;
    public float AttackerWear, DefenderWear;
    /// <summary>The attacker's and defender's zones are flesh, and so take the damage above (else it goes into wear).</summary>
    public bool AttackerFlesh, DefenderFlesh;
}


using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>What a parry did to the two weapons (<see cref="ParryMath.Exchange"/>).</summary>
public struct ParryResult
{
    /// <summary>How well the parry went (0..1): timing, placement and strength together.</summary>
    public float Quality;
    /// <summary>Whether it is a parry (the blow is turned and the attacker knocked off its line) and not a soft block.</summary>
    public bool Parried;
    /// <summary>The contact impulse (NÂ·s), the velocity kick for the attacker's weapon and for the defender's (m/s).</summary>
    public float Impulse;
    public Vector3 AttackerKick, DefenderKick;
    /// <summary>The most the attacker's tip will be displaced (m) before its spring brings it back.</summary>
    public float Peak;
    /// <summary>Share of the blow's damage that still lands (0 for a parry).</summary>
    public float Through;
}


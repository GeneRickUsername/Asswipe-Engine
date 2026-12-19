using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>How a hit delivers its energy; picks the penetration rule in <see cref="DamageModel"/>.</summary>
public enum DamageType : byte
{
    /// <summary>Bullets: BallisticPenetrationCalculatorSystem per armor layer, ricochet at steep angles.</summary>
    Ballistic = 0,
    /// <summary>Arrows and bolts: the same calculator (usually its Broadhead model), skip off hard plates more easily.</summary>
    Arrow,
    /// <summary>Swords, knives, axes: cut through layers by energy; stopped blades turn into blunt force.</summary>
    Blade,
    /// <summary>Clubs, hammers, kicks with boots: no penetration, energy passes through by each layer's blunt transfer.</summary>
    Blunt,
    /// <summary>Fists and bare kicks: blunt, but hard armor hurts the attacker (see <see cref="DamageResult.Recoil"/>).</summary>
    Unarmed,
    /// <summary>Thrown objects: sharp ones (sharpness &gt;= 0.5) cut like blades, the rest hit like blunt weapons.</summary>
    Throwable
}


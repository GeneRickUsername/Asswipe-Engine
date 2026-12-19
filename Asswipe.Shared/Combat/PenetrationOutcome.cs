using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>What happened at the armor.</summary>
public enum PenetrationOutcome : byte
{
    /// <summary>No armor covered the hit point.</summary>
    Unarmored = 0,
    /// <summary>Skipped off the surface: tiny damage, glancing reaction, the projectile flies on along <see cref="DamageResult.Deflected"/>.</summary>
    Ricochet,
    /// <summary>Did not get through any layer: blunt trauma only.</summary>
    Stopped,
    /// <summary>Pierced some layers or bit deep into one, but stopped inside the armor: reduced damage.</summary>
    Partial,
    /// <summary>Through every layer into the body.</summary>
    Full
}


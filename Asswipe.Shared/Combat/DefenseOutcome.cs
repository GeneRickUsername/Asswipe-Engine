using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>What the defender's guard, footwork or posture did with a hit before armor.</summary>
public enum DefenseOutcome : byte
{
    None = 0,
    /// <summary>Dodge leap / roll / back leap evasion frames: the hit passes through.</summary>
    Evaded,
    /// <summary>A high attack (or a head/neck shot) over a ducking defender.</summary>
    Ducked,
    /// <summary>Guard raised just in time: no damage, the attacker is knocked off balance.</summary>
    Parried,
    /// <summary>Taken on the guard or shield: chip damage and reduced impulse; shields resolve projectiles as armor.</summary>
    Blocked,
    /// <summary>Blocked, but the impulse beat the guard: reduced absorption and the defender staggers.</summary>
    GuardBroken
}


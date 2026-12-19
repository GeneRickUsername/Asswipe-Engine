using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>
/// What a hit does to flesh, which decides how it bleeds and what it leaves on the skin. Picked from the
/// <see cref="DamageType"/> and how far it got through the armor (<see cref="WoundRules.Of"/>), or set per weapon and attack.
/// </summary>
public enum WoundKind : byte
{
    /// <summary>Fists, clubs, falls, and anything stopped by armor: a bruise. Bleeds very little on the outside, but
    /// reaches deep (organs further from the hit point take damage) and bleeds inside.</summary>
    Crushing = 0,
    /// <summary>Bullets, arrows, points: a small hole. Bleeds a little.</summary>
    Piercing,
    /// <summary>Edges drawn across the body: an open cut along the swing. Bleeds a lot, from the whole length of the cut.</summary>
    Hacking
}


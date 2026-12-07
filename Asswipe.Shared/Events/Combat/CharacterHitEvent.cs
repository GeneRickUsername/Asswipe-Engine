using System.Numerics;
using Asswipe.Shared.Combat;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// A hit that reached a character's body (after armor and guards were resolved). The damage pipeline raises it; the
/// client's HitReactionSystem turns it into a flinch, partial ragdoll, knockdown or limp body.
/// </summary>
/// <param name="Bone">Bone whose collider was hit (any bone name; the nearest collider is used).</param>
/// <param name="Impulse">Momentum delivered to the body in N·s (after armor/guard absorption).</param>
public record struct CharacterHitEvent(
    Entity Target,
    string Bone,
    Vector3D<double> Point,
    Vector3 Direction,
    float Impulse,
    float Damage,
    HitFlags Flags);

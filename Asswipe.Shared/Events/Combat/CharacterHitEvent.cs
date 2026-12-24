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
/// <param name="Wound">What the hit did to the flesh (bruise, hole, cut): the marks on the skin and how it bleeds.</param>
/// <param name="CutAxis">Which way a cut runs along the skin (world, unit; the edge's travel); zero when unknown.</param>
/// <param name="Bleeds">How much it bleeds, against others of its <paramref name="Wound"/>.</param>
public record struct CharacterHitEvent(
    Entity Target,
    string Bone,
    Vector3D<double> Point,
    Vector3 Direction,
    float Impulse,
    float Damage,
    HitFlags Flags,
    WoundKind Wound = WoundKind.Crushing,
    Vector3 CutAxis = default,
    float Bleeds = 1f);

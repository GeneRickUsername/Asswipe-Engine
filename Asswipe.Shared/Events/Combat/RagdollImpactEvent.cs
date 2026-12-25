using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// A simulated ragdoll body smashed into something: the surface pushed it back by <paramref name="Speed"/> m/s along its normal
/// in one frame, beyond what gravity explains, and more than the rig's impact threshold. RagdollSystem raises it; DamageSystem turns it into blunt damage.
/// </summary>
/// <param name="Bone">Bone of the body that hit.</param>
/// <param name="Point">Where the body met the surface (world; the body's centre when the surface could not be found).</param>
/// <param name="Direction">Direction the body was moving before the impact (into the surface).</param>
/// <param name="Speed">Speed the surface took out along its normal (m/s), gravity removed: a slam counts in full, a slide
/// along the surface (friction) not at all.</param>
/// <param name="Damage">Damage the rig's impact settings give for it (before health).</param>
/// <param name="Harm">The kind of damage. Null: crushing.</param>
/// <param name="Quiet">Another part of a blow that has been heard already.</param>
public record struct RagdollImpactEvent(
    Entity Target,
    string Bone,
    HitZone Zone,
    Vector3D<double> Point,
    Vector3 Direction,
    float Speed,
    float Damage,
    Vector3 Normal = default,
    string? Harm = null,
    bool Quiet = false);

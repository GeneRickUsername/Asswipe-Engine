using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// A simulated ragdoll body smashed into something: it lost <paramref name="Speed"/> m/s in one frame, beyond what gravity
/// explains, and more than the rig's impact threshold. RagdollSystem raises it; DamageSystem turns it into blunt damage.
/// </summary>
/// <param name="Bone">Bone of the body that hit.</param>
/// <param name="Direction">Direction the body was moving before the impact (into the surface).</param>
/// <param name="Speed">Speed lost in the impact (m/s), gravity removed.</param>
/// <param name="Damage">Damage the rig's impact settings give for it (before health).</param>
public record struct RagdollImpactEvent(
    Entity Target,
    string Bone,
    HitZone Zone,
    Vector3D<double> Point,
    Vector3 Direction,
    float Speed,
    float Damage);

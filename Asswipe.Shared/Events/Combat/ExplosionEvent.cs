using Arch.Core;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>Broadcast whenever an <see cref="Asswipe.Shared.Components.Combat.ExplosiveComponent"/> detonates.</summary>
public record struct ExplosionEvent(
    Entity Source,
    Entity Owner,
    Vector3D<double> Position,
    float TntKg,
    float BlastRadius,
    int ShrapnelCount,
    float ShrapnelDamage);

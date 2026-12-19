using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>
/// One plate in the stack covering a hit point, with its current integrity (1 = new, 0 = destroyed). <paramref name="Normal"/>
/// is the plate's own outward surface normal where the hit crosses it (world), for plates with real geometry (armor
/// piece panels); zero means the plate lies on the hit surface (profile plates, shields).
/// </summary>
public readonly record struct ArmorStackEntry(ArmorPlateDefinition Plate, float Integrity, System.Numerics.Vector3 Normal = default);


using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>What stopped a defended hit: a rail (by name), the active zone, or the old guard arc.</summary>
public struct DefenseDetail
{
    public string? Rail;
    public float RailAbsorb;
    public bool InZone;
}


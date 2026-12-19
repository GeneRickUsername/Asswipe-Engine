using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>A weapon's block rail placed in the world.</summary>
public struct BlockRailWorld
{
    public string Name;
    public Vector3 A, B;
    public float Radius;
    public float Absorb;
    public bool CanParry;
}


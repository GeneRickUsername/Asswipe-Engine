using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>Closest static-geometry hit of a world ray.</summary>
public struct WorldHit
{
    public float Distance;
    public Vector3 Normal;
}


using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Shared.Combat;

/// <summary>A weapon's block rail placed in the world.</summary>
public struct BlockRailWorld
{
    public string Name;
    public Vector3D<double> A, B;
    public float Radius;
    public float Absorb;
    public bool CanParry;
}


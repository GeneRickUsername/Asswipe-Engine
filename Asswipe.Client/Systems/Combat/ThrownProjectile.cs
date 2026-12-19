using System.Numerics;
using Asswipe.Shared.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A thrown weapon in flight.</summary>
public sealed class ThrownProjectile
{
    public Entity Thrower;
    public string Weapon = string.Empty;
    public Vector3D<double> Position;
    public Vector3 Velocity;
    public DamageInput Input;
    public float Age;
    public AppliedHit? Hit;
}


using System.Numerics;
using Asswipe.Shared.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A thrown weapon in flight.</summary>
public sealed class ThrownProjectile
{
    public Entity Thrower;
    /// <summary>The actual world weapon entity in flight (kept alive and dropped on impact so thrown weapons never vanish).</summary>
    public Entity Item;
    public string Weapon = string.Empty;
    public Vector3D<double> Position;
    public Vector3 Velocity;
    public Vector3 SpinAxis;
    public float SpinSpeed;
    public DamageInput Input;
    public float Age;
    public AppliedHit? Hit;
}


using System.Numerics;

namespace Asswipe.Shared.Weapons;

/// <summary>Raised when a trigger press did something (a shot or a click). Origin/Direction are the aim ray.</summary>
public record struct FirearmTriggerEvent(Entity Shooter, TriggerResult Result, Silk.NET.Maths.Vector3D<double> Origin, Vector3 Direction, string Ammo, int ShotIndex)
{
    public Entity Projectile = Entity.Null;
}


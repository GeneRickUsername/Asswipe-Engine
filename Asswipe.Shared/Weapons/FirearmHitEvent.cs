using System.Numerics;

namespace Asswipe.Shared.Weapons;

/// <summary>A character hit by a server-resolved shot.</summary>
public record struct FirearmHitEvent(Entity Shooter, Entity Target, Vector3 Point, bool Head, float Damage, bool Killed);


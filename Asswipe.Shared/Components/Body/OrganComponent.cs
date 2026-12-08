using System.Numerics;

namespace Asswipe.Shared.Components.Body;

/// <summary>An organ entity (spawned by BodySystem as a child of a bone). Its hitbox is an ellipsoid in the bone frame.</summary>
public struct OrganComponent : IComponent
{
    public string Id;
    public OrganKind Kind;
    /// <summary>The character (rig root) the organ belongs to.</summary>
    public Entity Owner;
    public string Bone;
    /// <summary>Centre in the bone's rotation frame (metres, bone scale ignored).</summary>
    public Vector3 Offset;
    public Vector3 HalfExtents;
    public float Health;
    public float MaxHealth;
    public float PainScale;
    public float BleedScale;

    /// <summary>0 (destroyed) .. 1 (healthy).</summary>
    public readonly float Function => MaxHealth <= 0f ? 1f : Math.Clamp(Health / MaxHealth, 0f, 1f);
    public readonly bool Destroyed => Health <= 0f;
}

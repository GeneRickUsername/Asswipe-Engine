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
    /// <summary>Oxygen it needs (the brain most): below the oxygen line it loses health by this much.</summary>
    public float OxygenDemand;
    /// <summary>Share of a pain shock that cuts its efficiency.</summary>
    public float ShockSensitivity;
    /// <summary>How much an overfilled bloodstream hurts it.</summary>
    public float PressureSensitivity;
    /// <summary>What last hurt it ("trauma", "oxygen starvation", "overpressure", "toxin"): the cause of death if it is the brain.</summary>
    public string? LastCause;

    /// <summary>0 (destroyed) .. 1 (healthy).</summary>
    public readonly float Function => MaxHealth <= 0f ? 1f : Math.Clamp(Health / MaxHealth, 0f, 1f);
    public readonly bool Destroyed => Health <= 0f;

    /// <summary>
    /// How well it does its job (0..1): its integrity, less a pain <paramref name="shock"/> by its sensitivity
    /// (NerveComponent.Shock). The multiplier every organ job (pumping, breathing, filtering, digesting) uses.
    /// </summary>
    public readonly float Efficiency(float shock) => Function * (1f - Math.Clamp(shock, 0f, 1f) * Math.Clamp(ShockSensitivity, 0f, 1f));
}

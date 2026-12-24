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
    /// <summary>How the ellipsoid is turned in the bone's rotation frame.</summary>
    public Quaternion Rotation;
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

    /// <summary>It was taken out, or put in but not joined yet. Either way it does nothing.</summary>
    public bool Out, Loose;
    /// <summary>It doesn't heal, and does nothing without power.</summary>
    public bool Machine;
    /// <summary>Seconds of power left, and with a full battery.</summary>
    public float Charge, MostCharge;
    /// <summary>How well it does its job when it is whole. Flesh is 1.</summary>
    public float Strength;
    /// <summary>What it becomes when it is taken out. Empty: the usual item for flesh.</summary>
    public string Item;

    /// <summary>How well it works, 0 (destroyed, out, or without power) .. 1 (healthy).</summary>
    public readonly float Function => Out || Loose || Machine && Charge <= 0f ? 0f : MaxHealth <= 0f ? 1f : Math.Clamp(Health / MaxHealth, 0f, 1f) * (Machine ? Strength : 1f);
    public readonly bool Destroyed => Health <= 0f;

    /// <summary>
    /// How well it does its job (0..1): its integrity, less a pain <paramref name="shock"/> by its sensitivity
    /// (NerveComponent.Shock). The multiplier every organ job (pumping, breathing, filtering, digesting) uses.
    /// </summary>
    public readonly float Efficiency(float shock) => Function * (1f - Math.Clamp(shock, 0f, 1f) * Math.Clamp(ShockSensitivity, 0f, 1f));
}

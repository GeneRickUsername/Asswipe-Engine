using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Combat;

/// <summary>An incoming hit before armor. Velocities in m/s, mass in kg.</summary>
public struct DamageInput
{
    public DamageType Type;
    /// <summary>Projectile mass, or the effective striking mass of a melee weapon plus arm.</summary>
    public float MassKg;
    public float VelocityMps;
    /// <summary>Unit direction of travel (world).</summary>
    public Vector3 Direction;
    /// <summary>0 (blunt) .. 1 (razor edge / bodkin point). Blades and throwables.</summary>
    public float Sharpness;
    /// <summary>Damage to unarmored flesh, before the zone multiplier.</summary>
    public float BaseDamage;
    /// <summary>Projectile data for Ballistic/Arrow hits.</summary>
    public AmmunitionComponent Ammo;
    public bool HasAmmo;
    /// <summary>Melee/throw height band: high attacks miss a ducking defender.</summary>
    public AttackHeight Height;
    /// <summary>A swing or thrust (as opposed to a projectile). Guards without a shield only stop melee.</summary>
    public bool IsMelee;
    /// <summary>The guard was already settled (a clash that drove through it): skip the defense rules.</summary>
    public bool IgnoreGuard;
    /// <summary>A parry's weapon contact: the limb flinches, the body is never stepped or dropped by it (HitFlags.Contact).</summary>
    public bool Contact;
    /// <summary>The kind of damage it does when it gets through (a spear thrust pierces); unset: by <see cref="Type"/>.</summary>
    public ProtoId<DamagePrototype> Harm;
    /// <summary>What a projectile does to the layers of a body (its <see cref="LayerShot.Ammo"/> and speed are filled in when it gets there).</summary>
    public LayerShot Shot;
    /// <summary>How the striking edge or fist was moving when it landed (world, m/s); zero when unknown. A cut runs along it.</summary>
    public Vector3 Motion;

    public static DamageInput Projectile(DamageType type, in AmmunitionComponent ammo, float velocityMps, float baseDamage) => new()
    {
        Type = type,
        MassKg = MathF.Max(0.0001f, ammo.ProjectileMassGrams / 1000f),
        VelocityMps = velocityMps,
        Ammo = ammo,
        HasAmmo = true,
        Sharpness = 1f,
        BaseDamage = baseDamage,
        Direction = -Vector3.UnitZ
    };

    public static DamageInput Melee(DamageType type, float massKg, float velocityMps, float baseDamage, float sharpness = 0f) => new()
    {
        Type = type,
        MassKg = massKg,
        VelocityMps = velocityMps,
        BaseDamage = baseDamage,
        Sharpness = sharpness,
        Direction = -Vector3.UnitZ,
        IsMelee = type is DamageType.Blade or DamageType.Blunt or DamageType.Unarmed
    };

    public readonly DamageInput WithDirection(Vector3 direction)
    {
        var copy = this;
        copy.Direction = direction.LengthSquared() > 1e-10f ? Vector3.Normalize(direction) : -Vector3.UnitZ;
        return copy;
    }

    public readonly float KineticEnergy => 0.5f * MassKg * VelocityMps * VelocityMps;
    public readonly float Momentum => MassKg * VelocityMps;

    /// <summary>Flat damage on top (good or bad work). Never less than none.</summary>
    public void AddDamage(float more) => BaseDamage = MathF.Max(0f, BaseDamage + more);

    public void ApplySwingSpeed(float measured, float nominal, float maxRatio)
    {
        if (!float.IsFinite(measured) || !(nominal > 0f)) return;
        float ratio = Math.Clamp(measured / nominal, 0f, MathF.Max(0f, maxRatio));
        VelocityMps = nominal * ratio;
        BaseDamage *= ratio * ratio;
    }
}


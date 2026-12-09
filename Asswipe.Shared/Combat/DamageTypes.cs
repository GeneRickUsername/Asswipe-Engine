using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>How a hit delivers its energy; picks the penetration rule in <see cref="DamageModel"/>.</summary>
public enum DamageType : byte
{
    /// <summary>Bullets: BallisticPenetrationCalculatorSystem per armor layer, ricochet at steep angles.</summary>
    Ballistic = 0,
    /// <summary>Arrows and bolts: the same calculator (usually its Broadhead model), skip off hard plates more easily.</summary>
    Arrow,
    /// <summary>Swords, knives, axes: cut through layers by energy; stopped blades turn into blunt force.</summary>
    Blade,
    /// <summary>Clubs, hammers, kicks with boots: no penetration, energy passes through by each layer's blunt transfer.</summary>
    Blunt,
    /// <summary>Fists and bare kicks: blunt, but hard armor hurts the attacker (see <see cref="DamageResult.Recoil"/>).</summary>
    Unarmed,
    /// <summary>Thrown objects: sharp ones (sharpness &gt;= 0.5) cut like blades, the rest hit like blunt weapons.</summary>
    Throwable
}

/// <summary>What the defender's guard, footwork or posture did with a hit before armor.</summary>
public enum DefenseOutcome : byte
{
    None = 0,
    /// <summary>Dodge leap / roll / back leap evasion frames: the hit passes through.</summary>
    Evaded,
    /// <summary>A high attack (or a head/neck shot) over a ducking defender.</summary>
    Ducked,
    /// <summary>Guard raised just in time: no damage, the attacker is knocked off balance.</summary>
    Parried,
    /// <summary>Taken on the guard or shield: chip damage and reduced impulse; shields resolve projectiles as armor.</summary>
    Blocked,
    /// <summary>Blocked, but the impulse beat the guard: reduced absorption and the defender staggers.</summary>
    GuardBroken
}

/// <summary>What happened at the armor.</summary>
public enum PenetrationOutcome : byte
{
    /// <summary>No armor covered the hit point.</summary>
    Unarmored = 0,
    /// <summary>Skipped off the surface: tiny damage, glancing reaction, the projectile flies on along <see cref="DamageResult.Deflected"/>.</summary>
    Ricochet,
    /// <summary>Did not get through any layer: blunt trauma only.</summary>
    Stopped,
    /// <summary>Pierced some layers or bit deep into one, but stopped inside the armor: reduced damage.</summary>
    Partial,
    /// <summary>Through every layer into the body.</summary>
    Full
}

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
    public Asswipe.Shared.Prototypes.Combat.AttackHeight Height;
    /// <summary>A swing or thrust (as opposed to a projectile). Guards without a shield only stop melee.</summary>
    public bool IsMelee;
    /// <summary>The guard was already settled (a clash that drove through it): skip the defense rules.</summary>
    public bool IgnoreGuard;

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
}

/// <summary>Result of <see cref="DamageModel.Resolve"/>.</summary>
public struct DamageResult
{
    public PenetrationOutcome Outcome;
    /// <summary>Plates in the stack (0 when unarmored).</summary>
    public int PlatesHit;
    public int LayersPierced;
    /// <summary>Obliquity at the outer surface, degrees from the normal (plate slope included).</summary>
    public float ObliquityDegrees;
    /// <summary>Speed left after the armor (projectiles; the body still has to stop it).</summary>
    public float ResidualVelocityMps;
    /// <summary>Damage dealt to the body (after the zone multiplier).</summary>
    public float BodyDamage;
    /// <summary>Linear impulse (N*s) delivered to the body; drives the hit reaction.</summary>
    public float Impulse;
    /// <summary>Direction a ricochet leaves along (world).</summary>
    public Vector3 Deflected;
    /// <summary>0..1 shock sent back into the attacker (blade bounce, fist on steel). Defense uses it for deflects.</summary>
    public float Recoil;
    /// <summary>Integrity removed from each plate in the stack, outermost first (callers apply it).</summary>
    public float[] PlateWear;

    public readonly bool Glancing => Outcome is PenetrationOutcome.Ricochet or PenetrationOutcome.Stopped;

    public override readonly string ToString() =>
        $"{Outcome} plates {PlatesHit} layers {LayersPierced} obliq {ObliquityDegrees:0} deg, damage {BodyDamage:0.0}, impulse {Impulse:0.00} N*s, residual {ResidualVelocityMps:0} m/s, recoil {Recoil:0.00}";
}

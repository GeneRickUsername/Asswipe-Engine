using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>Bullet nose profile used by the parametric lathe-revolve cartridge generator.</summary>
public enum BulletTipKind : byte { RoundNose = 0, Spitzer, HollowPoint, FlatNose, Slug }

/// <summary>
/// A round or arrow (<c>- type: ammo</c>): the projectile numbers BallisticPenetrationCalculatorSystem needs, plus the
/// damage it does to an unarmored body at muzzle velocity.
/// </summary>
public sealed class AmmoPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Ballistic (bullets) or Arrow (arrows, bolts).</summary>
    public DamageType DamageType = DamageType.Ballistic;

    public PenetrationModelKind PenetrationModel = PenetrationModelKind.GillinghamShearPlug;
    // Empty for caseless rounds. Dimensions are in metres.
    public string Casing = string.Empty;
    public float CaseLength = 0.019f;
    public float CaseDiameter = 0.010f;
    /// <summary>Exposed bullet length (m); 0 auto-derives from caliber and tip kind.</summary>
    public float BulletLength;
    public BulletTipKind TipKind = BulletTipKind.RoundNose;
    /// <summary>Neck outer diameter (m); 0 auto-derives from ProjectileDiameterMm + wall thickness.</summary>
    public float NeckDiameter;
    public float ShoulderStart = 0.70f;
    public float ShoulderEnd = 0.84f;
    /// <summary>Rim outer diameter (m); 0 auto-derives from CaseDiameter and Rimless.</summary>
    public float RimDiameter;
    public float RimThickness = 0.0013f;
    public bool Rimless = true;
    /// <summary>Whether this round burns an incandescent tracer tail in flight.</summary>
    public bool Tracer;
    public Vector3 TracerColor = new(1f, 0.35f, 0.12f);

    /// <summary>Zero ballistic drop & aerodynamic slow-down (Ruin Splicer energy beams & plasma orbs).</summary>
    public bool ZeroGravityDrop;
    /// <summary>Distance (m) where atmospheric/focus energy attenuation starts (0 = no distance falloff).</summary>
    public float RangeFalloffStartM;
    /// <summary>Distance (m) where energy attenuation reaches <see cref="MinFalloffFactor"/>.</summary>
    public float RangeFalloffEndM;
    /// <summary>Minimum damage multiplier at or beyond <see cref="RangeFalloffEndM"/>.</summary>
    public float MinFalloffFactor = 0.25f;

    public float ProjectileMassGrams = 8f;
    public float ProjectileDiameterMm = 9f;
    public float MuzzleVelocityMps = 360f;
    public float DragCoefficient = 0.3f;
    public float PenetrationFactor = 0.12f;

    /// <summary>Damage to unarmored flesh at muzzle velocity, before the hit zone multiplier.</summary>
    public float BaseDamage = 35f;

    /// <summary>Damage it does in a body with layers for each joule it loses there.</summary>
    public float HarmPerJoule = 0.1f;
    /// <summary>How many times the energy it loses in soft layers: a rifle bullet tumbles, an arrow slides.</summary>
    public float Spread = 1f;
    /// <summary>Share of its damage that goes on as crushing when armor stops it.</summary>
    public float Crushes = 0.5f;
    /// <summary>The kinds of damage it does (<see cref="DamagePrototype"/>), as shares of 1. What it shatters is crushed besides.</summary>
    public Dictionary<string, float> Harm = new(StringComparer.Ordinal) { ["Piercing"] = 1f };

    public AmmunitionComponent ToComponent() => new()
    {
        PenetrationModel = PenetrationModel,
        ProjectileMassGrams = ProjectileMassGrams,
        ProjectileDiameterMm = ProjectileDiameterMm,
        MuzzleVelocityMps = MuzzleVelocityMps,
        DragCoefficient = DragCoefficient,
        PenetrationFactor = PenetrationFactor,
        ZeroGravityDrop = ZeroGravityDrop,
        RangeFalloffStartM = RangeFalloffStartM,
        RangeFalloffEndM = RangeFalloffEndM,
        MinFalloffFactor = MinFalloffFactor
    };

    public DamageInput ToInput(float velocityMps = 0f) => DamageInput.Projectile(DamageType, ToComponent(), velocityMps > 0f ? velocityMps : MuzzleVelocityMps, BaseDamage) with
    {
        Shot = new LayerShot { Harm = Harm, PerJoule = HarmPerJoule, Spread = Spread, Crushes = Crushes }
    };
}

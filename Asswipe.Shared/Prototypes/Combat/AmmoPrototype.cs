using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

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
        PenetrationFactor = PenetrationFactor
    };

    public DamageInput ToInput(float velocityMps = 0f) => DamageInput.Projectile(DamageType, ToComponent(), velocityMps > 0f ? velocityMps : MuzzleVelocityMps, BaseDamage) with
    {
        Shot = new LayerShot { Harm = Harm, PerJoule = HarmPerJoule, Spread = Spread, Crushes = Crushes }
    };
}

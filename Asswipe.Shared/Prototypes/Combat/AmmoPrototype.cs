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

    public AmmunitionComponent ToComponent() => new()
    {
        PenetrationModel = PenetrationModel,
        ProjectileMassGrams = ProjectileMassGrams,
        ProjectileDiameterMm = ProjectileDiameterMm,
        MuzzleVelocityMps = MuzzleVelocityMps,
        DragCoefficient = DragCoefficient,
        PenetrationFactor = PenetrationFactor
    };

    public DamageInput ToInput(float velocityMps = 0f) => DamageInput.Projectile(DamageType, ToComponent(), velocityMps > 0f ? velocityMps : MuzzleVelocityMps, BaseDamage);
}

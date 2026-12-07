using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One armor material (<c>- type: armorMaterial</c>): steel, kevlar, leather, chitin and so on. Armor plates stack layers
/// of these; <see cref="Asswipe.Shared.Combat.DamageModel"/> reads the numbers per damage type.
/// </summary>
public sealed class ArmorMaterialPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Ultimate tensile strength (MPa). Projectiles: fed to BallisticPenetrationCalculatorSystem.</summary>
    public float UtsMpa = 400f;

    /// <summary>0 (soft fabric) .. 1 (hardened steel/ceramic). Raises ricochet chances, bounces blades and hurts bare fists.</summary>
    public float Hardness = 0.5f;

    /// <summary>Energy (J) a blade spends per mm of this material it cuts through, at a square hit.</summary>
    public float CutResistance = 20f;

    /// <summary>
    /// Fraction of blunt energy that passes through 10 mm of this material (0 = absorbs everything, 1 = none).
    /// Thicker layers compound: transfer^(thickness / 10 mm).
    /// </summary>
    public float BluntTransfer = 0.6f;

    /// <summary>Obliquity (degrees from the surface normal) past which projectiles skip off instead of biting.</summary>
    public float RicochetAngleDegrees = 70f;

    /// <summary>Density (kg/m^3); editor readout of plate weight.</summary>
    public float Density = 7850f;

    /// <summary>Integrity lost per unit of penetration-depth fraction, i.e. how quickly the layer wears out.</summary>
    public float WearRate = 0.08f;
}

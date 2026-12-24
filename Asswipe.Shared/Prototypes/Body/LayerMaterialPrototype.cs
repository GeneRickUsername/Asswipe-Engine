using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// What a layer is made of (<c>- type: layerMaterial</c>), in a body or worn on it: skin, muscle, bone, chitin, steel, leather.
/// A hit runs down armor and flesh by the same rules.
/// </summary>
public sealed class LayerMaterialPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>Flat damage taken off a blow, by kind of damage. A kind that isn't named is not resisted.</summary>
    public Dictionary<string, float> Resist = new(StringComparer.Ordinal);
    /// <summary>The most harm a layer takes for each millimeter, by kind of damage. The rest goes on to the next layer.</summary>
    public Dictionary<string, float> Takes = new(StringComparer.Ordinal);

    /// <summary>Tensile strength (MPa) for the bullet formula, which needs more than 1.</summary>
    public float StrengthMpa = 3f;
    /// <summary>Share (0..1) of a bullet's harm that crushes here.</summary>
    public float CrushShare = 0.2f;
    /// <summary>A bullet's <see cref="Combat.AmmoPrototype.Spread"/> counts in it.</summary>
    public bool Soft;

    /// <summary>It moves the limb: the limb is as weak as this layer is hurt.</summary>
    public bool Moves;
    /// <summary>Broken under this share of its integrity. A limb with a broken layer is useless. 0: it never breaks.</summary>
    public float BreaksBelow;
    /// <summary>Cut through under this share of its integrity: when it is all that holds an arm or leg, that comes off. 0: never.</summary>
    public float PartsBelow;
    /// <summary>Harm to it neither hurts nor bleeds.</summary>
    public bool Numb;

    // ------------------------------------------------------------------ hard materials

    /// <summary>
    /// 0 (flesh) .. 1 (hardened steel). What a hard layer stops goes on as crushing. It also makes blades bounce and hurts
    /// bare fists.
    /// </summary>
    public float Hardness;
    /// <summary>Share of a stopped hit that gets through 10 mm of it. Thicker layers compound: transfer^(mm / 10).</summary>
    public float BluntTransfer = 1f;
    /// <summary>Shots at a steeper angle than this (degrees from square on) skip off it. 90: none do.</summary>
    public float RicochetAngleDegrees = 90f;
    /// <summary>Density (kg/m³), for the weight of armor.</summary>
    public float Density = 1000f;
    /// <summary>Integrity (of 1) that armor loses to a hit that gets all the way into it.</summary>
    public float WearRate = 0.08f;

    [YamlIgnore] public bool Hard => Hardness > 0f;
}

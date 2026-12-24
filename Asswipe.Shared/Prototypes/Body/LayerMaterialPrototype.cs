using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What a layer of a body is made of (<c>- type: layerMaterial</c>): skin, muscle, bone, chitin.</summary>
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
}

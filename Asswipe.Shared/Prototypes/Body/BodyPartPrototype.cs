using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What one part of a body is built of (<c>- type: bodyPart</c>), from the outside in.</summary>
public sealed class BodyPartPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>Outermost first. In an arm or leg they add up to its radius; in a chest or head they are a shell.</summary>
    public List<BodyLayer> Layers = [];

    /// <summary>What fills the middle of a shell. Unset: the layers go all the way in.</summary>
    public ProtoId<LayerMaterialPrototype> Inside;
    /// <summary>How hard harm that gets in is on the organs (a skull leaves nowhere to go).</summary>
    public float InsideHarm = 1f;

    /// <summary>The arm or leg comes off here when a cut goes through the innermost layer.</summary>
    public bool ComesOff;

    /// <summary>All the layers together (mm).</summary>
    [YamlIgnore]
    public float ThicknessMm
    {
        get
        {
            float sum = 0f;
            foreach (var layer in Layers) sum += layer.Mm;
            return sum;
        }
    }
}

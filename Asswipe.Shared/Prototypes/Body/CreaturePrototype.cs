using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// A creature's body put together from parts (<c>- type: creature</c>). An entity gets it with
/// <c>LoadMesh</c>, <c>meshPath: creature:&lt;id&gt;</c>.
/// </summary>
public sealed class CreaturePrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>It moves by poses made for its skeleton, and its entity says all about it. Its parts only bring the skin and bones.</summary>
    public bool Posed { get; set; }

    /// <summary>The part that the others are put on.</summary>
    public ProtoId<CreaturePartPrototype> Body { get; set; }
    /// <summary>The body's clay as it was shaped for this creature, with the same bones. Empty: as the part has it.</summary>
    public List<ClayBall> Shape { get; set; } = new();
    /// <summary>Its colors. Null, with none on the parts either: those of its material.</summary>
    public CreaturePaint? Paint { get; set; }
    /// <summary>Procedural shell-textured fur coat on the body (and parts without their own fur override).</summary>
    public CreatureFur? Fur { get; set; }
    /// <summary>Bone-local zero-texture fur brush stamps (grow tufts/manes or trim bald zones).</summary>
    public List<FurBrushStroke> FurBrushes { get; set; } = new();
    /// <summary>Optional procedural hair cards (scalp hair, beard, mane, wolf ruff, tail plume).</summary>
    public CreatureHair? Hair { get; set; }
    public List<CreatureJoint> Parts { get; set; } = new();
}

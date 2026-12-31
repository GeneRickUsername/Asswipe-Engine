using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// A body part that creatures are put together from (<c>- type: creaturePart</c>): a skinned model, or clay balls along a
/// spine. Its root is at zero and it points along +Y. The end that goes into a body can be open.
/// </summary>
public sealed class CreaturePartPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public PartKind Kind { get; set; }
    /// <summary>How it walks, if it is a leg.</summary>
    public PartStep Step { get; set; } = new();

    /// <summary>The model. Empty: it is clay.</summary>
    public string Mesh { get; set; } = string.Empty;
    /// <summary>The clay, from the root on. Each ball is a bone.</summary>
    public List<ClayBall> Balls { get; set; } = new();
    /// <summary>The clay has no skin over its root.</summary>
    public bool Open { get; set; }
    /// <summary>Points around the clay.</summary>
    public int Sides { get; set; } = 24;

    /// <summary>What its bones are. One that isn't here is what its name says.</summary>
    public List<PartBone> Bones { get; set; } = new();
    /// <summary>What is inside, on the part's own bones.</summary>
    public List<OrganDefinition> Organs { get; set; } = new();
}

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

    /// <summary>The part that the others are put on.</summary>
    public ProtoId<CreaturePartPrototype> Body { get; set; }
    public List<CreatureJoint> Parts { get; set; } = new();
}

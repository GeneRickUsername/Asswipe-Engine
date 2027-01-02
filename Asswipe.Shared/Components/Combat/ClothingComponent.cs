using Asswipe.Shared.Clothing;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Clothing made of parts by name (<c>- type: Clothing</c>, next to an <see cref="ArmorPieceComponent"/> that says where it is worn): soft ones worked out
/// from numbers and the wearer's body, and hard ones that are models on top of them. An entity whose parent has it says only what is different, such as
/// <c>soft: { Legs: { flare: 0.12 } }</c>.
/// </summary>
[MergesWithParent]
public struct ClothingComponent : IComponent
{
    /// <summary>What has a higher one is worn over what has a lower one.</summary>
    public int Layer;
    public Dictionary<string, SoftPart> Soft;
    public Dictionary<string, HardPart> Hard;

    /// <summary>Goes up when an editor changes a part, so that the clothing is made again.</summary>
    [YamlIgnore] public int Revision;

    public ClothingComponent()
    {
        Layer = 1;
        Soft = new Dictionary<string, SoftPart>();
        Hard = new Dictionary<string, HardPart>();
        Revision = 0;
    }

    public readonly IEnumerable<KeyValuePair<string, SoftPart>> WornSoft => (Soft ?? []).Where(p => p.Value is { Off: false });
    public readonly IEnumerable<KeyValuePair<string, HardPart>> WornHard => (Hard ?? []).Where(p => p.Value is { Off: false });
}

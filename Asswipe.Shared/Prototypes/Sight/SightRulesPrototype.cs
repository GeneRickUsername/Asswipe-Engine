using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Sight;

/// <summary>How far off players are told about things (<c>- type: sightRules</c>), in metres.</summary>
public sealed class SightRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    public float SmallCell = 64f, SmallRange = 300f;
    public float LargeCell = 512f, LargeRange = 5000f;
}

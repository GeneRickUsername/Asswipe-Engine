using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Space;

/// <summary>A star and what goes round it (<c>- type: solarSystem</c>). Anything a body goes round is listed before it.</summary>
public sealed class SolarSystemPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public List<SkyBody> Bodies = new();
}

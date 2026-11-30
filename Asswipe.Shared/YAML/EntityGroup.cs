using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public class EntityGroup
{
    [YamlMember(Alias = "proto")]
    public string Proto { get; set; } = string.Empty;

    [YamlMember(Alias = "entities")]
    public List<EntityEntry> Entities { get; set; } = new();
}


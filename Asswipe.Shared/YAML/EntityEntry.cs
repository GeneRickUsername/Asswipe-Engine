using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public class EntityEntry
{
    [YamlMember(Alias = "uid")]
    public int Uid { get; set; }

    [YamlMember(Alias = "components")]
    public List<Dictionary<string, object>> Components { get; set; } = new();
}


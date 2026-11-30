using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public class MapMeta
{
    [YamlMember(Alias = "format")]
    public int Format { get; set; }

    [YamlMember(Alias = "entityCount")]
    public int EntityCount { get; set; }
}


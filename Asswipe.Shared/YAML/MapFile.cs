using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

// Top-level map document structure
public class MapFile
{
    [YamlMember(Alias = "meta")]
    public MapMeta Meta { get; set; } = new();

    [YamlMember(Alias = "tilemap")]
    public Dictionary<int, string> Tilemap { get; set; } = new();

    [YamlMember(Alias = "entities")]
    public List<EntityGroup> Entities { get; set; } = new();
}

public class MapMeta
{
    [YamlMember(Alias = "format")]
    public int Format { get; set; }

    [YamlMember(Alias = "entityCount")]
    public int EntityCount { get; set; }
}

public class EntityGroup
{
    [YamlMember(Alias = "proto")]
    public string Proto { get; set; } = string.Empty;

    [YamlMember(Alias = "entities")]
    public List<EntityEntry> Entities { get; set; } = new();
}

public class EntityEntry
{
    [YamlMember(Alias = "uid")]
    public int Uid { get; set; }

    [YamlMember(Alias = "components")]
    public List<Dictionary<string, object>> Components { get; set; } = new();
}

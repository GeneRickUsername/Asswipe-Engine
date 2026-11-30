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



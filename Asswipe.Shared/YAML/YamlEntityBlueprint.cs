namespace Asswipe.Shared.YAML;

/// <summary>
/// In-memory representation of an un-compiled entity prototype deserialized from YAML.
/// </summary>
public class YamlEntityBlueprint
{
    public string Id { get; set; } = string.Empty;
    public string? Parent { get; set; }
    public Dictionary<string, Dictionary<string, object>> Components { get; set; } = new();
}
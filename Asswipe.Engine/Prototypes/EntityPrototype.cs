using Asswipe.Engine.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Engine.Prototypes;

public class EntityPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;
    public string? Parent { get; set; }
    public Dictionary<string, Dictionary<string, object>> Components { get; set; } = new();
}

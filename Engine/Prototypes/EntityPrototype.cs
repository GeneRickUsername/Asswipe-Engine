using Asswipe.Engine.YAML;

namespace Asswipe.Engine.Prototypes;

public class EntityPrototype : IPrototype
{
    public string ID { get; set; } = string.Empty;
    public string? Parent { get; set; }
    public Dictionary<string, Dictionary<string, object>> Components { get; set; } = new();
}

using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class EntityPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;
    public string? Parent;
    public Dictionary<string, Dictionary<string, object>> Components = new();
    /// <summary>What its own file says of the components that merge with the parent's (<see cref="MergesWithParentAttribute"/>). <see cref="Components"/> has the result.</summary>
    [YamlIgnore] public Dictionary<string, Dictionary<string, object>> Own = new();
}

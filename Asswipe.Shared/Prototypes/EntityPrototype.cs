using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class EntityPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;
    public string? Parent;
    /// <summary>Optional multi-parent inheritance list (<c>parents: [A, B]</c>); applied left-to-right.</summary>
    public List<string> Parents = new();
    /// <summary>When true, template only — excluded from spawn lists and playable catalogs.</summary>
    public bool Abstract;
    /// <summary>When true, this YAML document patches an existing entity prototype with the same <see cref="ID"/> in-place.</summary>
    [YamlIgnore] public bool IsPatch;
    /// <summary>Component type names explicitly stripped via <c>!Remove</c> or <c>remove: true</c>.</summary>
    [YamlIgnore] public HashSet<string> RemovedComponents = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, object>> Components = new();
    /// <summary>What its own file says of the components that merge with the parent's (<see cref="MergesWithParentAttribute"/>). <see cref="Components"/> has the result.</summary>
    [YamlIgnore] public Dictionary<string, Dictionary<string, object>> Own = new();

    public IEnumerable<string> EffectiveParents()
    {
        if (!string.IsNullOrEmpty(Parent)) yield return Parent;
        foreach (var p in Parents)
            if (!string.IsNullOrEmpty(p)) yield return p;
    }
}

using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.UI;

/// <summary>A child node inside a <see cref="WidgetPrototype"/>.</summary>
public class WidgetChildEntry
{
    /// <summary>Optional WidgetPrototype id to instantiate for this node.</summary>
    public string? Widget;

    /// <summary>Optional lookup name (see WidgetComponent.Name).</summary>
    public string? Name;

    /// <summary>Components added to (or overriding fields of) the referenced widget's components.</summary>
    public List<Dictionary<string, object>> Components = new();

    /// <summary>Extra children appended after the referenced widget's own children.</summary>
    public List<WidgetChildEntry> Children = new();
}


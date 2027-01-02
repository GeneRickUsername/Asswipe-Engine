using System.Reflection;
using Asswipe.Shared.Prototypes;

namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager
{
    private bool Merges(string component) =>
        ComponentRegistry.TryGetType(component, out Type type) && type.GetCustomAttribute<MergesWithParentAttribute>() != null;

    /// <summary>A new mapping: <paramref name="own"/> laid over <paramref name="parent"/>. Neither changes.</summary>
    private static Dictionary<string, object> Merged(Dictionary<string, object> parent, Dictionary<string, object> own)
    {
        var result = new Dictionary<string, object>(parent);
        foreach (var (key, value) in own) result[key] = Laid(result.GetValueOrDefault(key), value)!;
        return result;
    }

    private static object? Laid(object? parent, object? own)
    {
        if (own == null) return parent;
        if (parent is not Dictionary<object, object> below || own is not Dictionary<object, object> above) return own;
        var result = new Dictionary<object, object>(below);
        foreach (var (key, value) in above) result[key] = Laid(result.GetValueOrDefault(key), value)!;
        return result;
    }

    /// <summary>Gives a cached blueprint new fields of its own for a component that merges, and passes them on to everything that has it as a parent.</summary>
    private void TakeMerging(EntityPrototype proto, string component, Dictionary<string, object> own)
    {
        string key = proto.Own.Keys.Concat(proto.Components.Keys).FirstOrDefault(k => string.Equals(k, component, StringComparison.OrdinalIgnoreCase)) ?? component;
        proto.Own[key] = own;
        MergeAgain(proto, key);
    }

    private void MergeAgain(EntityPrototype proto, string key)
    {
        var parent = string.IsNullOrEmpty(proto.Parent) ? null : _prototypes.GetValueOrDefault(proto.Parent);
        var above = parent?.Components.GetValueOrDefault(key);
        var own = proto.Own.GetValueOrDefault(key);
        if (own == null && above == null) return;
        proto.Components[key] = own == null ? above! : above == null ? own : Merged(above, own);
        foreach (var child in _prototypes.Values.ToList())
            if (child != proto && string.Equals(child.Parent, proto.ID, StringComparison.OrdinalIgnoreCase)) MergeAgain(child, key);
    }
}

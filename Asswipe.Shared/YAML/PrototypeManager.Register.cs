namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager
{
    /// <summary>
    /// Adds or replaces a data prototype at runtime (editor saves, hot reload). Later <see cref="Index{T}"/> /
    /// <see cref="TryIndex{T}"/> calls return the new instance.
    /// </summary>
    public void RegisterDataPrototype<T>(T prototype) where T : class, IPrototype
    {
        ArgumentNullException.ThrowIfNull(prototype);

        if (!_dataPrototypes.TryGetValue(typeof(T), out var dict))
        {
            dict = new Dictionary<string, IPrototype>();
            _dataPrototypes[typeof(T)] = dict;
        }

        dict[prototype.ID] = prototype;
    }

    /// <summary>The entity blueprint for <paramref name="id"/> (parent components already merged), or null.</summary>
    public Prototypes.EntityPrototype? TryGetEntityPrototype(string id) =>
        _prototypes.TryGetValue(id, out var proto) ? proto : null;
    /// <summary>
    /// Re-reads one component of entity prototype <paramref name="entityId"/> from <paramref name="yamlText"/> (the
    /// file's new contents after an editor save) and swaps its fields into the cached blueprint <em>in place</em>, so
    /// prototypes inheriting the component (they share the same field dictionary) see the change too. One that inherited it
    /// itself until now gets its own, and its parent keeps what it had. Entities spawned afterwards get the new values. Returns false when the text has no such entity or component.
    /// </summary>
    public bool ReloadEntityComponent(string entityId, string componentType, string yamlText)
    {
        if (!_prototypes.TryGetValue(entityId, out var cached)) return false;
        var rawList = _deserializer.Deserialize<List<Dictionary<string, object>>>(yamlText);
        if (rawList == null) return false;

        foreach (var rawDoc in rawList)
        {
            var parsed = ParseBlueprintFromYamlData(rawDoc);
            if (parsed == null || !string.Equals(parsed.ID, entityId, StringComparison.OrdinalIgnoreCase)) continue;

            string? key = parsed.Components.Keys.FirstOrDefault(k => string.Equals(k, componentType, StringComparison.OrdinalIgnoreCase));
            if (key == null) return false;
            var fresh = parsed.Components[key];
            if (Merges(key)) { TakeMerging(cached, key, fresh); return true; }

            string? cachedKey = cached.Components.Keys.FirstOrDefault(k => string.Equals(k, componentType, StringComparison.OrdinalIgnoreCase));
            if (cachedKey == null) { cached.Components[key] = fresh; return true; }

            var target = cached.Components[cachedKey];
            if (Inherited(cached, target)) { GiveOwn(cached, target, fresh); return true; }
            target.Clear();
            foreach (var (field, value) in fresh) target[field] = value;
            return true;
        }
        return false;
    }

    /// <summary>Whether a blueprint's component is its parent's (they share the field dictionary).</summary>
    private bool Inherited(Prototypes.EntityPrototype proto, Dictionary<string, object> fields) =>
        !string.IsNullOrEmpty(proto.Parent) && _prototypes.TryGetValue(proto.Parent, out var parent) && parent.Components.Values.Any(c => ReferenceEquals(c, fields));

    /// <summary>Replaces an inherited component in a blueprint, and in those that inherited it through that one.</summary>
    private void GiveOwn(Prototypes.EntityPrototype proto, Dictionary<string, object> inherited, Dictionary<string, object> own)
    {
        string? key = proto.Components.FirstOrDefault(c => ReferenceEquals(c.Value, inherited)).Key;
        if (key == null) return;
        proto.Components[key] = own;
        foreach (var child in _prototypes.Values)
            if (child != proto && string.Equals(child.Parent, proto.ID, StringComparison.OrdinalIgnoreCase)) GiveOwn(child, inherited, own);
    }

    /// <summary>
    /// Registers (or refreshes) every entity document in <paramref name="yamlText"/>, e.g. a file an editor just wrote:
    /// new ids become blueprints (inheriting their parent's components), known ids get each component's fields swapped
    /// in place as <see cref="ReloadEntityComponent"/> does. Returns the ids it saw.
    /// </summary>
    public List<string> RegisterEntityText(string yamlText)
    {
        var ids = new List<string>();
        var rawList = _deserializer.Deserialize<List<Dictionary<string, object>>>(yamlText);
        if (rawList == null) return ids;
        foreach (var rawDoc in rawList)
        {
            var parsed = ParseBlueprintFromYamlData(rawDoc);
            if (parsed == null) continue;
            ids.Add(parsed.ID);
            if (!_prototypes.TryGetValue(parsed.ID, out var cached)) { BuildBlueprint(parsed); continue; }
            if (parsed.Components.Keys.Any(Merges)) cached.Parent = parsed.Parent;
            foreach (var (key, fresh) in parsed.Components)
            {
                if (Merges(key)) { TakeMerging(cached, key, fresh); continue; }
                string? cachedKey = cached.Components.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                if (cachedKey == null) { cached.Components[key] = fresh; continue; }
                var target = cached.Components[cachedKey];
                if (Inherited(cached, target)) { GiveOwn(cached, target, fresh); continue; }
                target.Clear();
                foreach (var (field, value) in fresh) target[field] = value;
            }
        }
        return ids;
    }
}

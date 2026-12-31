namespace Asswipe.Shared.Maps;

/// <summary>
/// A map file (<c>Assets/Maps/*.yml</c>, format 3): nothing but entities. Each one is a prototype, a <c>uid</c> that is
/// unique in the map and the component fields that differ from the prototype. The map's own settings are a component too
/// (<c>MapInfo</c> on a <see cref="SettingsPrototype"/> entity). The file groups entities by prototype:
/// <code>
/// meta: { format: 3, nextUid: 3 }
/// entities:
/// - proto: MapBrush
///   entities:
///   - uid: 2
///     components:
///     - { type: Transform, position: [0, -0.25, 0] }
///     - { type: MapBrush, size: [44, 0.5, 14] }
/// </code>
/// </summary>
public sealed class MapDocument
{
    public const int CurrentFormat = 3;
    public const string SettingsPrototype = "MapSettings";

    public int Format { get; set; } = CurrentFormat;

    /// <summary>The uid the next added entity gets. Saved with the map, so a deleted entity's uid is never handed out again.</summary>
    public int NextUid { get; set; } = 1;

    public List<MapEntity> Entities { get; } = new();

    public MapEntity? Find(int uid) => Entities.FirstOrDefault(e => e.Uid == uid);

    public MapEntity Add(string proto)
    {
        var e = new MapEntity { Uid = NextUid++, Proto = proto };
        Entities.Add(e);
        return e;
    }

    public MapEntity AddCopy(MapEntity source)
    {
        var e = Add(source.Proto);
        foreach (var c in source.Components) e.Components.Add(new Dictionary<string, object>(c));
        return e;
    }

    public bool Remove(int uid) => Entities.RemoveAll(e => e.Uid == uid) > 0;

    /// <summary>The entity carrying the map's <c>MapInfo</c>, if it has one.</summary>
    public MapEntity? Settings => Entities.OrderBy(e => e.Uid).FirstOrDefault(e => e.Proto == SettingsPrototype || e.Component("MapInfo") != null);

    /// <summary>The map's name as written in the file; empty if it has none.</summary>
    public string Name => Settings?.GetOverride("MapInfo", "name") as string ?? string.Empty;
}

/// <summary>One entity of a map file. <see cref="Components"/> holds overrides in prototype syntax (<c>type:</c> plus fields).</summary>
public sealed class MapEntity
{
    public int Uid { get; set; }

    private string _proto = string.Empty;
    public string Proto
    {
        get => _proto;
        set { _proto = value ?? string.Empty; Cache.Clear(); }
    }

    public List<Dictionary<string, object>> Components { get; } = new();

    /// <summary>Resolved components (prototype + overrides), see <see cref="MapComponents"/>. Cleared by every change here.</summary>
    internal readonly Dictionary<Type, object> Cache = new();

    public Dictionary<string, object>? Component(string type) =>
        Components.FirstOrDefault(c => c.TryGetValue("type", out var t) && string.Equals(t as string, type, StringComparison.OrdinalIgnoreCase));

    public object? GetOverride(string type, string field)
    {
        var c = Component(type);
        if (c == null) return null;
        string? key = Key(c, field);
        return key == null ? null : c[key];
    }

    public void SetOverride(string type, string field, object value)
    {
        var c = Component(type);
        if (c == null) Components.Add(c = new Dictionary<string, object> { ["type"] = type });
        c[Key(c, field) ?? field] = value;
        Cache.Clear();
    }

    /// <summary>Drops a field override, and with <paramref name="dropEmpty"/> the component once it overrides nothing.</summary>
    public void RemoveOverride(string type, string field, bool dropEmpty)
    {
        var c = Component(type);
        if (c == null) return;
        if (Key(c, field) is { } key) c.Remove(key);
        if (dropEmpty && c.Count == 1) Components.Remove(c);
        Cache.Clear();
    }

    private static string? Key(Dictionary<string, object> c, string field) =>
        c.Keys.FirstOrDefault(k => string.Equals(k, field, StringComparison.OrdinalIgnoreCase));
}

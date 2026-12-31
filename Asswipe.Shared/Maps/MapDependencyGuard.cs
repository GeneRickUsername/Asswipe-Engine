using Asswipe.Shared.Components.Space;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Prevents chains and cycles of map/craft dependencies (e.g. Map A -> Map B -> Map C, or A -> B -> A, or Craft -> Craft).
/// Rules:
/// 1. Craft blueprint maps (<c>Assets/Crafts</c>) MUST be leaf documents: zero <c>LevelStamp</c> and zero <c>MapSpace</c> references.
/// 2. Playable world maps (depth 0) may embed crafts/levels (depth 1), NEVER a second hop (depth >= 2) and NEVER self/cycles.
/// </summary>
public static class MapDependencyGuard
{
    /// <summary>Maximum allowed nesting depth from a playable world map (0 = root map, 1 = direct child craft/level; >= 2 forbidden).</summary>
    public const int MaxDepth = 1;

    /// <summary>Extracts every referenced child map/craft id from <c>LevelStamp</c> and <c>MapSpace</c> entities in <paramref name="doc"/>.</summary>
    public static List<string> DirectDependencies(MapDocument doc, PrototypeManager? prototypes = null)
    {
        var deps = new List<string>();
        foreach (var entry in doc.Entities)
        {
            if (TryGetStringField(entry, "LevelStamp", "level", out string levelId) && !string.IsNullOrWhiteSpace(levelId))
                deps.Add(levelId);
            else if (prototypes != null && prototypes.Has<LevelStampComponent>(entry))
            {
                string id = prototypes.Get<LevelStampComponent>(entry).Level;
                if (!string.IsNullOrWhiteSpace(id)) deps.Add(id);
            }

            if (TryGetStringField(entry, "MapSpace", "map", out string mapId) && !string.IsNullOrWhiteSpace(mapId))
                deps.Add(mapId);
            else if (prototypes != null && prototypes.Has<MapSpaceComponent>(entry))
            {
                string id = prototypes.Get<MapSpaceComponent>(entry).Map;
                if (!string.IsNullOrWhiteSpace(id)) deps.Add(id);
            }
        }
        return deps;
    }

    /// <summary>Returns true when <paramref name="entry"/> is a map/level indirection (<c>LevelStamp</c> or <c>MapSpace</c>).</summary>
    public static bool IsMapReference(MapEntity entry, PrototypeManager? prototypes = null)
    {
        if (HasComponentType(entry, "LevelStamp") || HasComponentType(entry, "MapSpace")) return true;
        if (prototypes != null && (prototypes.Has<LevelStampComponent>(entry) || prototypes.Has<MapSpaceComponent>(entry))) return true;
        return false;
    }

    /// <summary>Validates that a Craft blueprint map is strictly a leaf with zero nested map/craft dependencies.</summary>
    public static bool ValidateCraft(string craftId, MapDocument doc, PrototypeManager? prototypes, out string error)
    {
        var deps = DirectDependencies(doc, prototypes);
        if (deps.Count > 0)
        {
            error = $"Craft '{craftId}' cannot contain nested map/stamp references ({string.Join(", ", deps.Distinct(StringComparer.OrdinalIgnoreCase))}); crafts must be self-contained to prevent map dependency chains.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Validates that embedding/loading <paramref name="childId"/> inside <paramref name="parentChain"/> creates
    /// neither a cycle nor a dependency chain deeper than <see cref="MaxDepth"/>.
    /// </summary>
    public static bool ValidateEmbed(
        IReadOnlyList<string> parentChain,
        string childId,
        MapDocument childDoc,
        PrototypeManager? prototypes,
        out string error)
    {
        if (string.IsNullOrWhiteSpace(childId))
        {
            error = "Referenced map/craft id is empty.";
            return false;
        }

        // Cycle check against every ancestor in the active chain
        for (int i = 0; i < parentChain.Count; i++)
        {
            if (string.Equals(parentChain[i], childId, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Cyclic map dependency blocked: {string.Join(" -> ", parentChain)} -> {childId}.";
                return false;
            }
        }

        // Depth check: parentChain has root (index 0). Adding child gives depth = parentChain.Count.
        if (parentChain.Count > MaxDepth)
        {
            error = $"Map dependency chain blocked: {string.Join(" -> ", parentChain)} -> {childId} exceeds max depth {MaxDepth}.";
            return false;
        }

        // Child itself cannot reference further maps/crafts when it sits at MaxDepth (prevents A -> B -> C chains!)
        var childDeps = DirectDependencies(childDoc, prototypes);
        if (parentChain.Count >= MaxDepth && childDeps.Count > 0)
        {
            error = $"Chained map dependency blocked: '{childId}' references ({string.Join(", ", childDeps.Distinct(StringComparer.OrdinalIgnoreCase))}). Nested map chains are forbidden.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Full static graph check for a root map: verifies no cycle and no dependency chain longer than <see cref="MaxDepth"/>.
    /// </summary>
    public static bool ValidateGraph(
        string rootId,
        MapDocument rootDoc,
        Func<string, MapDocument?> resolveDoc,
        PrototypeManager? prototypes,
        out string error)
    {
        var chain = new List<string> { rootId };
        foreach (var childId in DirectDependencies(rootDoc, prototypes))
        {
            var childDoc = resolveDoc(childId);
            if (childDoc == null) continue;
            if (!ValidateEmbed(chain, childId, childDoc, prototypes, out error))
                return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool HasComponentType(MapEntity entry, string typeName)
    {
        if (string.Equals(entry.Proto, typeName, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var comp in entry.Components)
            if (comp.TryGetValue("type", out var t) && t is string s && string.Equals(s, typeName, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool TryGetStringField(MapEntity entry, string compType, string field, out string value)
    {
        foreach (var comp in entry.Components)
        {
            if (comp.TryGetValue("type", out var t) && t is string s && string.Equals(s, compType, StringComparison.OrdinalIgnoreCase) &&
                comp.TryGetValue(field, out var raw) && raw is string val)
            {
                value = val;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }
}

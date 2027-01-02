using YamlDotNet.RepresentationModel;

namespace Asswipe.Shared.YAML;

/// <summary>
/// YAML AST directives for partial prototype definitions, inheritance overrides, and deletions.
/// Supports both tagged syntax (<c>!Remove</c>, <c>!Index:N</c>, <c>!Replace</c>) and plain YAML flags
/// (<c>partial: true</c>, <c>patch: true</c>, <c>delete: true</c>, <c>remove: true</c>, <c>abstract: true</c>, <c>type: prototypeDelete</c>).
/// </summary>
public static class YamlPatchOps
{
    public const string RemoveTag = "!Remove";
    public const string ReplaceTag = "!Replace";
    public const string IndexTagPrefix = "!Index:";

    /// <summary>Wraps a list operation parsed from a YAML sequence element (e.g. <c>- !Remove Item</c> or <c>- !Index:0 First</c>).</summary>
    public sealed class SequenceOp
    {
        public required SequenceOpKind Kind { get; init; }
        public int Index { get; init; }
        public object? Value { get; init; }
    }

    public enum SequenceOpKind
    {
        Remove,
        InsertAt
    }

    /// <summary>Sentinel value representing a removed mapping key or component (<c>field: !Remove</c>).</summary>
    public sealed class RemovedMarker
    {
        public static readonly RemovedMarker Instance = new();
        private RemovedMarker() { }
    }

    /// <summary>Wraps a list or dictionary annotated with <c>!Replace</c> so it overwrites instead of merging.</summary>
    public sealed class ReplaceWrapper
    {
        public object? Value { get; }
        public ReplaceWrapper(object? value) => Value = value;
    }

    /// <summary>Bulk prototype deletion rule parsed from <c>type: prototypeDelete</c>.</summary>
    public sealed class PrototypeDeleteRule
    {
        public List<string> Ids { get; } = new();
        public Dictionary<string, List<string>> DataIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> EntityPrefixes { get; } = new();
        public HashSet<string> KeepIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses a top-level YAML sequence file using <see cref="YamlStream"/> so custom tags (<c>!Remove</c>,
    /// <c>!Index:N</c>, <c>!Replace</c>) are preserved as structured patch operations.
    /// </summary>
    public static List<Dictionary<string, object?>>? ParseDocumentList(string yamlContent)
    {
        if (string.IsNullOrWhiteSpace(yamlContent)) return null;
        var stream = new YamlStream();
        using var reader = new StringReader(yamlContent);
        stream.Load(reader);
        if (stream.Documents.Count == 0) return null;
        if (stream.Documents[0].RootNode is not YamlSequenceNode seq) return null;

        var docs = new List<Dictionary<string, object?>>(seq.Children.Count);
        foreach (var child in seq.Children)
        {
            if (child is YamlMappingNode map)
                docs.Add(ConvertRootMapping(map));
        }
        return docs;
    }

    private static Dictionary<string, object?> ConvertRootMapping(YamlMappingNode map)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (kNode, vNode) in map.Children)
        {
            string key = ScalarText(kNode);
            dict[key] = ConvertNode(vNode);
        }
        return dict;
    }

    private static object? ConvertNode(YamlNode node)
    {
        string tag = node.Tag.IsEmpty ? string.Empty : node.Tag.Value;

        if (IsTag(tag, RemoveTag))
        {
            if (node is YamlScalarNode s && string.IsNullOrEmpty(s.Value))
                return RemovedMarker.Instance;
            return new SequenceOp { Kind = SequenceOpKind.Remove, Value = ConvertNodeUntagged(node) };
        }

        if (tag.StartsWith(IndexTagPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(tag[IndexTagPrefix.Length..], out int idx))
        {
            return new SequenceOp { Kind = SequenceOpKind.InsertAt, Index = Math.Max(0, idx), Value = ConvertNodeUntagged(node) };
        }

        if (IsTag(tag, ReplaceTag))
            return new ReplaceWrapper(ConvertNodeUntagged(node));

        return ConvertNodeUntagged(node);
    }

    private static object? ConvertNodeUntagged(YamlNode node)
    {
        switch (node)
        {
            case YamlScalarNode scalar:
                return ParseScalar(scalar);

            case YamlSequenceNode seq:
                var list = new List<object?>(seq.Children.Count);
                foreach (var item in seq.Children)
                    list.Add(ConvertNode(item));
                return list;

            case YamlMappingNode map:
                var dict = new Dictionary<object, object?>(map.Children.Count);
                foreach (var (kNode, vNode) in map.Children)
                    dict[ScalarText(kNode)] = ConvertNode(vNode);
                return dict;

            default:
                return null;
        }
    }

    private static string ScalarText(YamlNode node) => node is YamlScalarNode s ? (s.Value ?? string.Empty) : node.ToString();

    private static object? ParseScalar(YamlScalarNode s)
    {
        if (s.Style == YamlDotNet.Core.ScalarStyle.Plain)
        {
            if (s.Value == null || s.Value == "~" || s.Value.Equals("null", StringComparison.OrdinalIgnoreCase))
                return null;
            if (s.Value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return s.Value ?? string.Empty;
    }

    private static bool IsTag(string tag, string expected) =>
        tag.Equals(expected, StringComparison.OrdinalIgnoreCase);

    public static bool IsTruthy(object? value) => value switch
    {
        bool b => b,
        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
        _ => false
    };

    /// <summary>
    /// Deep-merges <paramref name="overlay"/> onto <paramref name="baseMap"/> (immutable: returns a fresh copy).
    /// Supports <see cref="RemovedMarker"/>, <see cref="ReplaceWrapper"/>, and <see cref="SequenceOp"/> list patches.
    /// </summary>
    public static Dictionary<string, object> DeepMergeStrings(
        Dictionary<string, object> baseMap,
        Dictionary<string, object> overlay,
        bool mergeLists)
    {
        var result = CloneStringDict(baseMap);
        foreach (var (key, rawVal) in overlay)
        {
            if (rawVal is RemovedMarker)
            {
                result.Remove(key);
                continue;
            }
            if (rawVal is SequenceOp { Kind: SequenceOpKind.Remove })
            {
                result.Remove(key);
                continue;
            }

            result.TryGetValue(key, out var existing);
            var merged = MergeValue(existing, rawVal, mergeLists);
            if (merged == null) result.Remove(key);
            else result[key] = merged;
        }
        return result;
    }

    /// <summary>
    /// Deep-merges an untyped YAML mapping (<see cref="Dictionary{Object, Object}"/>) with patch ops.
    /// </summary>
    public static object? MergeValue(object? below, object? above, bool mergeLists)
    {
        if (above is RemovedMarker) return null;
        if (above is ReplaceWrapper rw) return StripPatchWrappers(rw.Value);
        if (above == null) return below;

        if (below is Dictionary<object, object?> belowNullable && above is Dictionary<object, object?> aboveNullable)
            return MergeNullableObjectDicts(belowNullable, aboveNullable, mergeLists);

        if (below is IList<object?> belowList && above is IList<object?> aboveList)
            return MergeLists(belowList, aboveList, mergeLists);

        return StripPatchWrappers(above);
    }

    private static Dictionary<object, object> MergeObjectDicts(
        Dictionary<object, object> below,
        Dictionary<object, object> above,
        bool mergeLists)
    {
        var res = new Dictionary<object, object>(below);
        foreach (var (k, v) in above)
        {
            if (v is RemovedMarker || v is SequenceOp { Kind: SequenceOpKind.Remove })
            {
                res.Remove(k);
                continue;
            }
            res.TryGetValue(k, out var existing);
            var merged = MergeValue(existing, v, mergeLists);
            if (merged == null) res.Remove(k);
            else res[k] = merged;
        }
        return res;
    }

    private static Dictionary<object, object?> MergeNullableObjectDicts(
        Dictionary<object, object?> below,
        Dictionary<object, object?> above,
        bool mergeLists)
    {
        var res = new Dictionary<object, object?>(below);
        foreach (var (k, v) in above)
        {
            if (v is RemovedMarker || v is SequenceOp { Kind: SequenceOpKind.Remove })
            {
                res.Remove(k);
                continue;
            }
            res.TryGetValue(k, out var existing);
            var merged = MergeValue(existing, v, mergeLists);
            if (merged == null) res.Remove(k);
            else res[k] = merged;
        }
        return res;
    }

    private static List<object> MergeLists(IList<object?> below, IList<object?> above, bool mergeLists)
    {
        bool hasOps = above.Any(x => x is SequenceOp);
        if (!mergeLists && !hasOps)
            return above.Select(StripPatchWrappers).Where(x => x != null).Cast<object>().ToList();

        var res = below.Select(StripPatchWrappers).Where(x => x != null).Cast<object>().ToList();
        foreach (var item in above)
        {
            if (item is SequenceOp op)
            {
                if (op.Kind == SequenceOpKind.Remove)
                {
                    RemoveMatching(res, op.Value);
                }
                else if (op.Kind == SequenceOpKind.InsertAt)
                {
                    var clean = StripPatchWrappers(op.Value);
                    if (clean != null)
                    {
                        int at = Math.Clamp(op.Index, 0, res.Count);
                        res.Insert(at, clean);
                    }
                }
            }
            else
            {
                var clean = StripPatchWrappers(item);
                if (clean != null) res.Add(clean);
            }
        }
        return res;
    }

    private static void RemoveMatching(List<object> list, object? target)
    {
        if (target == null) return;
        string? targetStr = target as string ?? (target is Dictionary<object, object?> m ? LookupKey(m, "id") ?? LookupKey(m, "type") : null);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var el = list[i];
            if (Equals(el, target)) { list.RemoveAt(i); continue; }
            if (targetStr != null)
            {
                if (el is string s && string.Equals(s, targetStr, StringComparison.OrdinalIgnoreCase))
                {
                    list.RemoveAt(i);
                    continue;
                }
                if (el is Dictionary<object, object> d)
                {
                    string? k = LookupKeyObj(d, "id") ?? LookupKeyObj(d, "type");
                    if (k != null && string.Equals(k, targetStr, StringComparison.OrdinalIgnoreCase))
                        list.RemoveAt(i);
                }
            }
        }
    }

    private static string? LookupKey(Dictionary<object, object?> map, string key)
    {
        foreach (var (k, v) in map)
            if (string.Equals(k?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                return v?.ToString();
        return null;
    }

    private static string? LookupKeyObj(Dictionary<object, object> map, string key)
    {
        foreach (var (k, v) in map)
            if (string.Equals(k?.ToString(), key, StringComparison.OrdinalIgnoreCase))
                return v?.ToString();
        return null;
    }

    /// <summary>Converts AST nodes into clean plain objects safe for YamlDotNet re-serialization.</summary>
    public static object? StripPatchWrappers(object? value)
    {
        switch (value)
        {
            case null or RemovedMarker:
                return null;
            case ReplaceWrapper rw:
                return StripPatchWrappers(rw.Value);
            case SequenceOp op:
                return op.Kind == SequenceOpKind.Remove ? null : StripPatchWrappers(op.Value);
            case Dictionary<object, object?> map:
                var cleanMap = new Dictionary<object, object>();
                foreach (var (k, v) in map)
                {
                    var cv = StripPatchWrappers(v);
                    if (cv != null) cleanMap[k] = cv;
                }
                return cleanMap;
            case Dictionary<string, object?> smap:
                var cleanSMap = new Dictionary<string, object>();
                foreach (var (k, v) in smap)
                {
                    var cv = StripPatchWrappers(v);
                    if (cv != null) cleanSMap[k] = cv;
                }
                return cleanSMap;
            case IList<object?> list:
                var cleanList = new List<object>();
                foreach (var item in list)
                {
                    var ci = StripPatchWrappers(item);
                    if (ci != null) cleanList.Add(ci);
                }
                return cleanList;
            default:
                return value;
        }
    }

    public static Dictionary<string, object> CloneStringDict(Dictionary<string, object> src)
    {
        var copy = new Dictionary<string, object>(src.Count);
        foreach (var (k, v) in src)
            copy[k] = CloneValue(v)!;
        return copy;
    }

    private static object? CloneValue(object? v) => v switch
    {
        Dictionary<string, object> sd => CloneStringDict(sd),
        Dictionary<object, object> od => od.ToDictionary(kv => kv.Key, kv => CloneValue(kv.Value)!),
        List<object> l => l.Select(CloneValue).Where(x => x != null).Cast<object>().ToList(),
        _ => v
    };
}

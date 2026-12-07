using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Writes IK settings edited in the Constraints Editor back into the entity prototype YAML that defines its
/// <c>FabrikChainSource</c> component, as a text patch so the hand-written file keeps its layout and comments:
/// <list type="bullet">
/// <item>each chain (matched by <c>endEffectorBone</c>) gets its <c>poleDirection</c>, <c>iterations</c> and
/// <c>tolerance</c> lines updated in place (or added);</item>
/// <item>the component's <c>constraints:</c> list is regenerated (end-of-line comments are kept per bone and key).</item>
/// </list>
/// Everything outside those lines is left byte for byte as it was.
/// </summary>
public static class IkConstraintAuthoring
{
    public const string ComponentName = "FabrikChainSource";

    /// <summary>Copies a constraint list (entries are structs, the list is new).</summary>
    public static List<IKBoneConstraint> Clone(IEnumerable<IKBoneConstraint>? list) => list != null ? new List<IKBoneConstraint>(list) : new List<IKBoneConstraint>();

    // -------------------------------------------------------------------------------------------------------------
    // Finding the file
    // -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The YAML file (under <paramref name="root"/>) and prototype id that define the FabrikChainSource component
    /// <paramref name="entityId"/> uses: the entity itself, or the nearest parent it inherits the component from.
    /// </summary>
    public static bool TryFindDefiningFile(string root, string entityId, out string path, out string definingId, out string error)
    {
        path = definingId = error = string.Empty;
        if (!Directory.Exists(root)) { error = $"Prototype folder '{root}' not found."; return false; }

        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            .ToList();

        string id = entityId;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (id.Length > 0 && seen.Add(id))
        {
            string? file = null;
            string[]? lines = null;
            Span doc = default;
            foreach (var f in files)
            {
                var l = File.ReadAllLines(f);
                if (TryFindEntity(l, id, out doc)) { file = f; lines = l; break; }
            }
            if (file == null || lines == null) { error = $"No YAML file defines entity '{id}'."; return false; }

            if (TryFindComponent(lines, doc, ComponentName, out _))
            {
                path = file;
                definingId = id;
                return true;
            }
            id = ReadDocScalar(lines, doc, "parent") ?? string.Empty;
        }

        error = $"Entity '{entityId}' (and its parents) has no {ComponentName} component.";
        return false;
    }

    // -------------------------------------------------------------------------------------------------------------
    // Patch
    // -------------------------------------------------------------------------------------------------------------

    /// <summary>Line range [Start, End) in a file's lines.</summary>
    public readonly record struct Span(int Start, int End);

    /// <summary>
    /// Returns <paramref name="text"/> with <paramref name="entityId"/>'s FabrikChainSource chains and constraints
    /// updated (see the class summary), or null with an <paramref name="error"/>.
    /// </summary>
    public static string? Patch(string text, string entityId, IReadOnlyList<FabrikChainSpec> chains, IReadOnlyList<IKBoneConstraint> constraints, out string error)
    {
        error = string.Empty;
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        bool trailingNewline = text.EndsWith('\n');
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (trailingNewline) lines.RemoveAt(lines.Count - 1);

        if (!TryFindEntity(lines, entityId, out var doc)) { error = $"Entity '{entityId}' is not in this file."; return null; }
        if (!TryFindComponent(lines, doc, ComponentName, out var block)) { error = $"'{entityId}' has no {ComponentName} component here."; return null; }

        int itemIndent = Indent(lines[block.Start]) + 2; // keys of the component item

        // --- chains: patch scalar keys per chain item ---
        int totalAdded = 0;
        if (TryFindKey(lines, block, itemIndent, "chains", out int chainsLine))
        {
            var chainsRange = ChildRange(lines, chainsLine, block.End, itemIndent);
            // Bottom-up, so lines inserted into one item do not shift the items still to patch.
            var items = ListItems(lines, chainsRange);
            for (int it = items.Count - 1; it >= 0; it--)
            {
                var item = items[it];
                string? effector = ReadItemValue(lines, item, "endEffectorBone");
                if (effector == null) continue;
                int c = -1;
                for (int i = 0; i < chains.Count; i++)
                    if (string.Equals(chains[i].EndEffectorBone, effector, StringComparison.Ordinal)) { c = i; break; }
                if (c < 0) continue;

                var spec = chains[c];
                int added = 0;
                bool hasPole = ReadItemValue(lines, item, "poleDirection") != null;
                if (hasPole || spec.PoleDirection.LengthSquared() > 1e-10f)
                    added += SetItemValue(lines, ref item, "poleDirection", V(spec.PoleDirection));
                if (spec.Iterations > 0) added += SetItemValue(lines, ref item, "iterations", spec.Iterations.ToString(CultureInfo.InvariantCulture));
                if (spec.Tolerance > 0f) added += SetItemValue(lines, ref item, "tolerance", PrototypeFileWriter.F(spec.Tolerance));
                // Two-bone tuning: written when set, or when the item already has the key (so it can be cleared). A key
                // whose value already reads the same is left as written (keeps the author's formatting and comments).
                void Put(string key, string value, bool set, Func<string, bool> same)
                {
                    string? old = ReadItemValue(lines, item, key);
                    if (old != null ? same(old) : !set) return;
                    added += SetItemValue(lines, ref item, key, value);
                }
                void Vec(string key, Vector3 v) => Put(key, V(v), v.LengthSquared() > 1e-10f, old => TryParseVector(old, out var o) && Vector3.DistanceSquared(o, v) < 1e-10f);
                void Num(string key, float v) => Put(key, PrototypeFileWriter.F(v), v != 0f,
                    old => float.TryParse(StripComment(old), NumberStyles.Float, CultureInfo.InvariantCulture, out float o) && MathF.Abs(o - v) < 1e-6f);
                Put("solver", spec.Solver.ToString(), spec.Solver != IKSolverKind.Auto, old => string.Equals(StripComment(old), spec.Solver.ToString(), StringComparison.OrdinalIgnoreCase));
                Vec("poleFallback", spec.PoleFallback);
                Vec("bendAxis", spec.BendAxis);
                Num("softReach", spec.SoftReach);
                Put("avoidBody", spec.AvoidBody ? "true" : "false", spec.AvoidBody, old => string.Equals(StripComment(old), spec.AvoidBody ? "true" : "false", StringComparison.OrdinalIgnoreCase));
                Num("limbRadius", spec.LimbRadius);
                Num("effectorConeDegrees", spec.EffectorConeDegrees);
                Num("poleFromEffectorWeight", spec.PoleFromEffectorWeight);
                totalAdded += added;
            }
            // Re-find (line numbers shifted by any inserted keys) for the constraints step below.
            doc = doc with { End = doc.End + totalAdded };
            if (!TryFindComponent(lines, doc, ComponentName, out block)) { error = "Lost the component while patching."; return null; }
        }

        // --- constraints: regenerate the list ---
        var oldComments = new Dictionary<(string Bone, string Key), string>();
        List<string> generated;
        if (TryFindKey(lines, block, itemIndent, "constraints", out int consLine))
        {
            var range = ChildRange(lines, consLine, block.End, itemIndent);
            int listIndent = itemIndent;
            foreach (var item in ListItems(lines, range))
            {
                listIndent = Indent(lines[item.Start]);
                string bone = ReadItemValue(lines, item, "boneName") ?? string.Empty;
                for (int i = item.Start; i < item.End; i++)
                {
                    if (!TryParseKeyLine(lines[i], out _, out string key, out _, out string comment) || comment.Length == 0) continue;
                    oldComments[(bone, key)] = comment;
                }
            }

            generated = Generate(constraints, listIndent, oldComments);
            SplitComment(lines[consLine], out string head, out string consComment);
            string keyPart = head.TrimEnd();
            if (keyPart.EndsWith("[]")) keyPart = keyPart[..^2].TrimEnd();
            lines[consLine] = keyPart + (generated.Count == 0 ? " []" : "") + consComment;
            lines.RemoveRange(range.Start, range.End - range.Start);
            lines.InsertRange(range.Start, generated);
        }
        else if (constraints.Count > 0)
        {
            generated = Generate(constraints, itemIndent, oldComments);
            int at = LastContentLine(lines, block) + 1;
            lines.Insert(at, new string(' ', itemIndent) + "constraints:");
            lines.InsertRange(at + 1, generated);
        }

        string result = string.Join(newline, lines);
        return trailingNewline ? result + newline : result;
    }

    private static List<string> Generate(IReadOnlyList<IKBoneConstraint> constraints, int listIndent, Dictionary<(string Bone, string Key), string> comments)
    {
        var output = new List<string>();
        string pad = new(' ', listIndent);
        foreach (var c in constraints)
        {
            if (c.Type == IKConstraintType.None || string.IsNullOrWhiteSpace(c.BoneName)) continue;
            var keys = new List<(string Key, string Value)>
            {
                ("boneName", PrototypeFileWriter.Quote(c.BoneName)),
                ("type", c.Type.ToString())
            };
            if (c.Type == IKConstraintType.Cone)
            {
                keys.Add(("maxAngleDegrees", D(c.MaxAngleDegrees)));
            }
            else if (c.Type == IKConstraintType.Hinge)
            {
                keys.Add(("hingeAxis", V(c.HingeAxis)));
                keys.Add(("minAngleDegrees", D(c.MinAngleDegrees)));
                keys.Add(("maxHingeAngleDegrees", D(c.MaxHingeAngleDegrees)));
                if (c.AllowTwist) keys.Add(("allowTwist", "true"));
            }

            for (int k = 0; k < keys.Count; k++)
            {
                string line = (k == 0 ? pad + "- " : pad + "  ") + keys[k].Key + ": " + keys[k].Value;
                if (comments.TryGetValue((c.BoneName, keys[k].Key), out var comment)) line += comment;
                output.Add(line);
            }
        }
        return output;
    }

    private static string StripComment(string value)
    {
        int hash = value.IndexOf('#');
        return (hash >= 0 ? value[..hash] : value).Trim().Trim('"');
    }

    private static bool TryParseVector(string value, out Vector3 v)
    {
        v = default;
        var parts = StripComment(value).Trim('[', ']', ' ').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;
        var f = new float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return false;
        v = new Vector3(f[0], f[1], f[2]);
        return true;
    }

    /// <summary>A vector the way the prototype files write them ([1.0, 0.0, -0.25]).</summary>
    private static string V(Vector3 v) => $"[{D(v.X)}, {D(v.Y)}, {D(v.Z)}]";

    private static string D(float degrees)
    {
        string s = PrototypeFileWriter.F(degrees);
        return s.Contains('.') ? s : s + ".0";
    }

    // -------------------------------------------------------------------------------------------------------------
    // Line-level YAML helpers (block style, as the prototype files are written)
    // -------------------------------------------------------------------------------------------------------------

    private static readonly Regex KeyLine = new(@"^(\s*(?:-\s+)?)([A-Za-z_][A-Za-z0-9_]*):(.*)$", RegexOptions.Compiled);

    private static int Indent(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        return i;
    }

    private static bool IsBlankOrComment(string line)
    {
        string t = line.Trim();
        return t.Length == 0 || t.StartsWith('#');
    }

    /// <summary>Splits off an end-of-line comment (" # ..."), returning it with its leading spaces.</summary>
    private static void SplitComment(string line, out string head, out string comment)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"') inQuote = !inQuote;
            else if (ch == '#' && !inQuote && i > 0 && line[i - 1] == ' ')
            {
                int start = i;
                while (start > 0 && line[start - 1] == ' ') start--;
                head = line[..start];
                comment = line[start..];
                return;
            }
        }
        head = line;
        comment = string.Empty;
    }

    private static bool TryParseKeyLine(string line, out string prefix, out string key, out string value, out string comment)
    {
        prefix = key = value = comment = string.Empty;
        if (IsBlankOrComment(line)) return false;
        SplitComment(line, out string head, out comment);
        var m = KeyLine.Match(head);
        if (!m.Success) return false;
        prefix = m.Groups[1].Value;
        key = m.Groups[2].Value;
        value = m.Groups[3].Value.Trim();
        return true;
    }

    private static string Unquote(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && (v[0] == '"' && v[^1] == '"' || v[0] == '\'' && v[^1] == '\'')) v = v[1..^1];
        return v;
    }

    /// <summary>A top-level <c>- type: entity</c> document with <c>id: entityId</c>.</summary>
    public static bool TryFindEntity(IReadOnlyList<string> lines, string entityId, out Span doc)
    {
        doc = default;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith("- ", StringComparison.Ordinal)) continue;
            int end = i + 1;
            while (end < lines.Count && !lines[end].StartsWith("- ", StringComparison.Ordinal)) end++;
            var span = new Span(i, end);
            string? type = ReadDocScalar(lines, span, "type");
            string? id = ReadDocScalar(lines, span, "id");
            if (string.Equals(type, "entity", StringComparison.OrdinalIgnoreCase) && string.Equals(id, entityId, StringComparison.OrdinalIgnoreCase))
            {
                doc = span;
                return true;
            }
            i = end - 1;
        }
        return false;
    }

    /// <summary>A scalar key of a top-level document (its first line or at indent 2).</summary>
    private static string? ReadDocScalar(IReadOnlyList<string> lines, Span doc, string key)
    {
        for (int i = doc.Start; i < doc.End; i++)
        {
            if (!TryParseKeyLine(lines[i], out string prefix, out string k, out string v, out _)) continue;
            if (k == key && (i == doc.Start ? prefix == "- " : prefix.Length == 2 && Indent(lines[i]) == 2)) return Unquote(v);
        }
        return null;
    }

    /// <summary>The component item <c>- type: name</c> inside a document, up to the next component item.</summary>
    public static bool TryFindComponent(IReadOnlyList<string> lines, Span doc, string name, out Span block)
    {
        block = default;
        for (int i = doc.Start; i < doc.End && i < lines.Count; i++)
        {
            if (!TryParseKeyLine(lines[i], out string prefix, out string key, out string value, out _)) continue;
            if (key != "type" || !prefix.TrimStart().StartsWith('-') || i == doc.Start) continue;
            if (!string.Equals(Unquote(value), name, StringComparison.OrdinalIgnoreCase)) continue;

            int indent = Indent(lines[i]);
            int end = i + 1;
            while (end < doc.End && end < lines.Count && (IsBlankOrComment(lines[end]) || Indent(lines[end]) > indent)) end++;
            // Comments right before the next item at (or left of) the item's own indent describe that next item.
            while (end - 1 > i && IsBlankOrComment(lines[end - 1]) && (lines[end - 1].Trim().Length == 0 || Indent(lines[end - 1]) <= indent)) end--;
            block = new Span(i, end);
            return true;
        }
        return false;
    }

    private static bool TryFindKey(IReadOnlyList<string> lines, Span block, int indent, string key, out int line)
    {
        for (int i = block.Start + 1; i < block.End; i++)
        {
            if (TryParseKeyLine(lines[i], out string prefix, out string k, out _, out _) && k == key && prefix.Length == indent && !prefix.Contains('-'))
            {
                line = i;
                return true;
            }
        }
        line = -1;
        return false;
    }

    /// <summary>The lines nested under a key line (deeper than <paramref name="keyIndent"/>, or list items at the same indent).</summary>
    private static Span ChildRange(IReadOnlyList<string> lines, int keyLine, int limit, int keyIndent)
    {
        int end = keyLine + 1;
        while (end < limit)
        {
            string l = lines[end];
            if (IsBlankOrComment(l)) { end++; continue; }
            int ind = Indent(l);
            if (ind > keyIndent || ind == keyIndent && l.TrimStart().StartsWith("- ", StringComparison.Ordinal)) { end++; continue; }
            break;
        }
        // Trailing comments / blanks at or left of the key's indent belong to what follows.
        while (end - 1 > keyLine && IsBlankOrComment(lines[end - 1]) && (lines[end - 1].Trim().Length == 0 || Indent(lines[end - 1]) <= keyIndent)) end--;
        return new Span(keyLine + 1, end);
    }

    /// <summary>Items of a block list (each from its "- " line to the next one at the same indent).</summary>
    private static List<Span> ListItems(IReadOnlyList<string> lines, Span range)
    {
        var items = new List<Span>();
        int itemIndent = -1;
        int start = -1;
        for (int i = range.Start; i < range.End; i++)
        {
            string l = lines[i];
            if (IsBlankOrComment(l)) continue;
            bool dash = l.TrimStart().StartsWith("- ", StringComparison.Ordinal);
            if (dash && (itemIndent < 0 || Indent(l) == itemIndent))
            {
                if (start >= 0) items.Add(new Span(start, TrimTrailing(lines, start, i)));
                itemIndent = Indent(l);
                start = i;
            }
        }
        if (start >= 0) items.Add(new Span(start, TrimTrailing(lines, start, range.End)));
        return items;
    }

    private static int TrimTrailing(IReadOnlyList<string> lines, int start, int end)
    {
        while (end - 1 > start && IsBlankOrComment(lines[end - 1])) end--;
        return end;
    }

    private static int LastContentLine(IReadOnlyList<string> lines, Span block)
    {
        int last = block.Start;
        for (int i = block.Start; i < block.End; i++)
            if (!IsBlankOrComment(lines[i])) last = i;
        return last;
    }

    private static string? ReadItemValue(IReadOnlyList<string> lines, Span item, string key)
    {
        int keyIndent = Indent(lines[item.Start]) + 2;
        for (int i = item.Start; i < item.End; i++)
        {
            if (!TryParseKeyLine(lines[i], out string prefix, out string k, out string v, out _) || k != key) continue;
            if (prefix.Length == keyIndent) return Unquote(v);
        }
        return null;
    }

    /// <summary>Sets <c>key: value</c> in a list item (keeping an end-of-line comment). Returns lines inserted (0 or 1).</summary>
    private static int SetItemValue(List<string> lines, ref Span item, string key, string value)
    {
        int keyIndent = Indent(lines[item.Start]) + 2;
        for (int i = item.Start; i < item.End; i++)
        {
            if (!TryParseKeyLine(lines[i], out string prefix, out string k, out _, out string comment) || k != key || prefix.Length != keyIndent) continue;
            lines[i] = prefix + key + ": " + value + comment;
            return 0;
        }
        int at = item.End;
        lines.Insert(at, new string(' ', keyIndent) + key + ": " + value);
        item = item with { End = item.End + 1 };
        return 1;
    }

    // -------------------------------------------------------------------------------------------------------------
    // Save
    // -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Patches the file that defines <paramref name="entityId"/>'s FabrikChainSource (source tree, and the runtime copy
    /// next to the executable when that is a different folder). Returns the source path and the prototype written to.
    /// </summary>
    public static string Save(string entityId, IReadOnlyList<FabrikChainSpec> chains, IReadOnlyList<IKBoneConstraint> constraints, out string definingId, out string patchedText)
    {
        string sourceRoot = PoseAuthoring.ResolveSourcePrototypesDirectory();
        if (!TryFindDefiningFile(sourceRoot, entityId, out string path, out definingId, out string error))
            throw new InvalidOperationException(error);

        string text = File.ReadAllText(path);
        patchedText = Patch(text, definingId, chains, constraints, out error) ?? throw new InvalidOperationException(error);
        File.WriteAllText(path, patchedText);

        string runtimeRoot = Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
        if (Directory.Exists(runtimeRoot) && !string.Equals(Path.GetFullPath(sourceRoot), runtimeRoot, StringComparison.Ordinal))
        {
            string runtimePath = Path.Combine(runtimeRoot, Path.GetRelativePath(sourceRoot, path));
            if (File.Exists(runtimePath))
            {
                string? runtimeText = Patch(File.ReadAllText(runtimePath), definingId, chains, constraints, out _);
                if (runtimeText != null) File.WriteAllText(runtimePath, runtimeText);
            }
        }
        return path;
    }
}

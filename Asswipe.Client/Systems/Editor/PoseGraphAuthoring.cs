using System.Text;
using System.Text.RegularExpressions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Writes the Pose Graph editor's connection edits back into the weapon's <c>poseGraph:</c> in its prototype file
/// (Assets/Prototypes/Combat/Weapons.yml for Fists). Only each node's <c>next:</c> pool and <c>times:</c> map are rewritten,
/// in place on the node's own line, so comments, ordering and every other field stay as written. Nodes must be one-line
/// flow maps (<c>- { name: Jab, ..., next: [..] }</c>), the way the file authors them. The source tree is patched, and the
/// copy next to the executable too, so a restart without a rebuild keeps the edit.
/// </summary>
public static class PoseGraphAuthoring
{
    public static string Save(CombatWeaponPrototype weapon, out int nodesWritten)
    {
        string sourceRoot = PoseAuthoring.ResolveSourcePrototypesDirectory();
        string? path = FindWeaponFile(sourceRoot, weapon.ID) ?? throw new InvalidOperationException($"No prototype file under {sourceRoot} defines combat weapon '{weapon.ID}'.");
        string text = File.ReadAllText(path);
        string patched = Patch(text, weapon, out nodesWritten, out string error) ?? throw new InvalidOperationException(error);
        File.WriteAllText(path, patched);

        string runtimeRoot = Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
        if (Directory.Exists(runtimeRoot) && !string.Equals(Path.GetFullPath(sourceRoot), runtimeRoot, StringComparison.Ordinal))
        {
            string runtimePath = Path.Combine(runtimeRoot, Path.GetRelativePath(sourceRoot, path));
            if (File.Exists(runtimePath) && Patch(File.ReadAllText(runtimePath), weapon, out _, out _) is { } rt)
                File.WriteAllText(runtimePath, rt);
        }
        return path;
    }

    public static string? FindWeaponFile(string root, string weaponId)
    {
        if (!Directory.Exists(root)) return null;
        foreach (var file in Directory.EnumerateFiles(root, "*.yml", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var lines = File.ReadAllLines(file);
            if (WeaponBlock(lines, weaponId, out _, out _)) return file;
        }
        return null;
    }

    /// <summary>Lines [start, end) of the <c>- type: combatWeapon</c> item whose id is <paramref name="id"/>.</summary>
    private static bool WeaponBlock(IReadOnlyList<string> lines, string id, out int start, out int end)
    {
        start = end = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!Regex.IsMatch(lines[i], @"^-\s+type:\s*combatWeapon\s*$")) continue;
            int j = i + 1;
            while (j < lines.Count && !lines[j].StartsWith("- ", StringComparison.Ordinal)) j++;
            for (int k = i + 1; k < j; k++)
            {
                var m = Regex.Match(lines[k], @"^\s+id:\s*""?([^""#\s]+)""?\s*(#.*)?$");
                if (m.Success && m.Groups[1].Value == id) { start = i; end = j; return true; }
            }
            i = j - 1;
        }
        return false;
    }

    /// <summary>The text with every node's pool and times rewritten from <paramref name="weapon"/>, or null (and why).</summary>
    public static string? Patch(string text, CombatWeaponPrototype weapon, out int nodesWritten, out string error)
    {
        nodesWritten = 0;
        error = string.Empty;
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (!WeaponBlock(lines, weapon.ID, out int start, out int end)) { error = $"Combat weapon '{weapon.ID}' not found."; return null; }

        int graph = -1, graphIndent = 0;
        for (int i = start; i < end; i++)
        {
            var m = Regex.Match(lines[i], @"^(\s*)poseGraph:\s*(#.*)?$");
            if (m.Success) { graph = i; graphIndent = m.Groups[1].Value.Length; break; }
        }
        if (graph < 0) { error = $"'{weapon.ID}' has no poseGraph: block in its file."; return null; }

        var found = new HashSet<string>(StringComparer.Ordinal);
        for (int i = graph + 1; i < end; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int indent = line.Length - trimmed.Length;
            if (indent < graphIndent || (indent == graphIndent && !trimmed.StartsWith("- ", StringComparison.Ordinal))) break;
            var nm = Regex.Match(line, @"^\s*-\s*\{\s*name:\s*""?([A-Za-z0-9_.\-]+)""?\s*,");
            if (!nm.Success) continue;
            var node = weapon.PoseNode(nm.Groups[1].Value);
            if (node == null) continue;
            lines[i] = PatchNodeLine(line, node);
            found.Add(node.Name);
            nodesWritten++;
        }
        var missing = weapon.PoseGraph.Where(n => !found.Contains(n.Name)).Select(n => n.Name).ToList();
        if (missing.Count > 0)
        {
            error = $"These poses aren't one-line '- {{ name: ... }}' items in the file, so they can't be patched: {string.Join(", ", missing)}.";
            return null;
        }
        return string.Join(newline, lines);
    }

    /// <summary>One node line with its <c>next:</c> and <c>times:</c> replaced (times added before next, or dropped when empty).</summary>
    public static string PatchNodeLine(string line, AttackDefinition node)
    {
        string next = "next: [" + string.Join(", ", node.Next) + "]";
        string? times = node.Times is { Count: > 0 }
            ? "times: { " + string.Join(", ", node.Times.Select(kv => $"{kv.Key}: {PrototypeFileWriter.F(kv.Value)}")) + " }"
            : null;

        // Drop the old times entry (with the comma before or after it).
        line = Regex.Replace(line, @",\s*times:\s*\{[^}]*\}", "");
        line = Regex.Replace(line, @"times:\s*\{[^}]*\}\s*,\s*", "");

        if (Regex.IsMatch(line, @"next:\s*\[[^\]]*\]"))
            line = Regex.Replace(line, @"next:\s*\[[^\]]*\]", (times != null ? times + ", " : "") + next);
        else
        {
            int close = line.LastIndexOf('}');
            if (close < 0) return line;
            string before = line[..close].TrimEnd();
            line = before + ", " + (times != null ? times + ", " : "") + next + " " + line[close..];
        }
        return line;
    }
}

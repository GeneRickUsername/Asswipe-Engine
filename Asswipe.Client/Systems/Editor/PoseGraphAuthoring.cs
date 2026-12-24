using System.Text.RegularExpressions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Writes the Pose Graph editor's connection edits back into the weapon's <c>poseGraph:</c> in its prototype file
/// (a <c>combatWeapon</c> document, or the <c>combatGraph</c> document in Assets/Prototypes/Combat/Graphs when the weapon names one). Each existing node's <c>next:</c> pool, <c>times:</c> map and
/// <c>returnTo:</c> and attacking limbs are rewritten in place on the node's own line, so comments, ordering and every other field stay as
/// written; poses added in the editor are written as new lines after the last one, and removed poses' lines are dropped. Nodes must be one-line
/// flow maps (<c>- { name: Jab, ..., next: [..] }</c>), the way the file authors them. The source tree is patched, and the
/// copy next to the executable too, so a restart without a rebuild keeps the edit.
/// </summary>
public static class PoseGraphAuthoring
{
    public static string Save(CombatWeaponPrototype weapon, out int nodesWritten)
    {
        string sourceRoot = PoseAuthoring.ResolveSourcePrototypesDirectory();
        // A weapon that names a pose graph (graph: HammerGraph) keeps its nodes in that combatGraph document, shared by every
        // weapon using it; any other keeps them in its own combatWeapon document.
        string target = string.IsNullOrEmpty(weapon.Graph) ? weapon.ID : weapon.Graph;
        string? path = FindWeaponFile(sourceRoot, target) ?? throw new InvalidOperationException($"No prototype file under {sourceRoot} defines combat weapon or graph '{target}'.");
        string text = File.ReadAllText(path);
        string patched = Patch(text, weapon, out nodesWritten, out string error, target) ?? throw new InvalidOperationException(error);
        File.WriteAllText(path, patched);

        string runtimeRoot = Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
        if (Directory.Exists(runtimeRoot) && !string.Equals(Path.GetFullPath(sourceRoot), runtimeRoot, StringComparison.Ordinal))
        {
            string runtimePath = Path.Combine(runtimeRoot, Path.GetRelativePath(sourceRoot, path));
            if (File.Exists(runtimePath) && Patch(File.ReadAllText(runtimePath), weapon, out _, out _, target) is { } rt)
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

    /// <summary>Lines [start, end) of the <c>- type: combatWeapon</c> or <c>combatGraph</c> item whose id is <paramref name="id"/>.</summary>
    private static bool WeaponBlock(IReadOnlyList<string> lines, string id, out int start, out int end)
    {
        start = end = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!Regex.IsMatch(lines[i], @"^-\s+type:\s*(combatWeapon|combatGraph)\s*$")) continue;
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
    public static string? Patch(string text, CombatWeaponPrototype weapon, out int nodesWritten, out string error, string? blockId = null)
    {
        nodesWritten = 0;
        error = string.Empty;
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        blockId ??= weapon.ID;
        if (!WeaponBlock(lines, blockId, out int start, out int end)) { error = $"Combat weapon or graph '{blockId}' not found."; return null; }

        PatchPenalty(lines, start, ref end, weapon.MovesetPenalty);

        int graph = -1, graphIndent = 0;
        for (int i = start; i < end; i++)
        {
            var m = Regex.Match(lines[i], @"^(\s*)poseGraph:\s*(#.*)?$");
            if (m.Success) { graph = i; graphIndent = m.Groups[1].Value.Length; break; }
        }
        if (graph < 0) { error = $"'{weapon.ID}' has no poseGraph: block in its file."; return null; }

        var found = new HashSet<string>(StringComparer.Ordinal);
        int lastItem = graph, itemIndent = graphIndent;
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
            if (node == null)
            {
                // A pose taken out in the editor: drop its line.
                lines.RemoveAt(i);
                end--;
                i--;
                nodesWritten++;
                continue;
            }
            if (!found.Add(node.Name)) continue;
            string patchedLine = PatchNodeLine(line, node);
            patchedLine = PatchReturnTo(patchedLine, node);
            lines[i] = patchedLine;
            lastItem = i;
            itemIndent = indent;
            nodesWritten++;
        }
        // Poses added in the editor: new lines after the last one, in the graph's order.
        int insertAt = lastItem + 1;
        foreach (var n in weapon.PoseGraph)
        {
            if (found.Contains(n.Name)) continue;
            lines.Insert(insertAt++, new string(' ', itemIndent) + NodeLine(n));
            nodesWritten++;
        }
        return string.Join(newline, lines);
    }

    /// <summary>Writes the moveset penalty as a <c>movesetPenalty:</c> line in the block (replacing one, else after its id line; a zero with no line writes nothing).</summary>
    private static void PatchPenalty(List<string> lines, int start, ref int end, int penalty)
    {
        int idLine = -1, own = -1;
        for (int i = start + 1; i < end; i++)
        {
            if (idLine < 0 && Regex.IsMatch(lines[i], @"^\s+id:\s")) idLine = i;
            if (Regex.IsMatch(lines[i], @"^\s+movesetPenalty:\s")) { own = i; break; }
        }
        if (own >= 0)
        {
            string indent = lines[own].Substring(0, lines[own].Length - lines[own].TrimStart().Length);
            lines[own] = $"{indent}movesetPenalty: {penalty}";
        }
        else if (penalty != 0 && idLine >= 0)
        {
            string indent = lines[idLine].Substring(0, lines[idLine].Length - lines[idLine].TrimStart().Length);
            lines.Insert(idLine + 1, $"{indent}movesetPenalty: {penalty}");
            end++;
        }
    }

    /// <summary>A whole new node as a one-line flow map, with the fields a pose-graph node uses (defaults left out).</summary>
    public static string NodeLine(AttackDefinition n)
    {
        string F(float v) => PrototypeFileWriter.F(v);
        var parts = new List<string> { $"name: {n.Name}", $"stage: {n.Stage}", $"pose: {n.Pose.Id}" };
        parts.Add($"time: {F(n.Time)}");
        if (n.Stage != PoseStage.Windup) parts.Add($"hold: {F(n.Hold)}");
        if (n.ReturnTo != "Guard") parts.Add($"returnTo: {n.ReturnTo}");
        if (n.Direction != MoveDirection.Any) parts.Add($"direction: {n.Direction}");
        if (n.HasRange) { parts.Add($"minRange: {F(n.MinRange)}"); parts.Add($"maxRange: {F(n.MaxRange)}"); }
        parts.Add($"limb: {n.Limb}");
        if (n.Stage == PoseStage.Strike)
        {
            if (!string.IsNullOrEmpty(n.Aim)) parts.Add($"aim: {n.Aim}");
            if (n.Height != AttackHeight.Mid) parts.Add($"height: {n.Height}");
            parts.Add($"speedScale: {F(n.SpeedScale)}");
            parts.Add($"damageScale: {F(n.DamageScale)}");
            parts.Add($"power: {F(n.Power)}");
            if (n.Zone is { } zone) parts.Add($"zone: {zone}");
            if (n.BodyShare >= 0f) parts.Add($"bodyShare: {F(n.BodyShare)}");
        }
        if (n.Stage == PoseStage.Block)
        {
            parts.Add($"height: {n.Height}");
            parts.Add($"deflect: {n.Deflect}");
        }
        if (n.Times is { Count: > 0 }) parts.Add("times: { " + string.Join(", ", n.Times.Select(kv => $"{kv.Key}: {F(kv.Value)}")) + " }");
        parts.Add("next: [" + string.Join(", ", n.Next) + "]");
        return "- { " + string.Join(", ", parts) + " }";
    }

    /// <summary>A node line with its <c>returnTo:</c> set (added before <c>next:</c> when it is not the default, dropped
    /// when it is).</summary>
    public static string PatchReturnTo(string line, AttackDefinition node)
    {
        bool isDefault = node.ReturnTo == CombatWeaponPrototype.DefaultGuardName;
        if (Regex.IsMatch(line, @"returnTo:\s*""?[A-Za-z0-9_.\-]+""?"))
        {
            if (!isDefault) return Regex.Replace(line, @"returnTo:\s*""?[A-Za-z0-9_.\-]+""?", "returnTo: " + node.ReturnTo);
            line = Regex.Replace(line, @",\s*returnTo:\s*""?[A-Za-z0-9_.\-]+""?", "");
            return Regex.Replace(line, @"returnTo:\s*""?[A-Za-z0-9_.\-]+""?\s*,\s*", "");
        }
        if (isDefault) return line;
        var m = Regex.Match(line, @"(,\s*)(times:\s*\{|next:\s*\[)");
        if (m.Success) return line[..m.Index] + ", returnTo: " + node.ReturnTo + line[m.Index..];
        int close = line.LastIndexOf('}');
        return close < 0 ? line : line[..close].TrimEnd() + ", returnTo: " + node.ReturnTo + " " + line[close..];
    }

    /// <summary>One node line with its <c>next:</c> and <c>times:</c> replaced (times added before next, or dropped when empty).</summary>
    public static string PatchNodeLine(string line, AttackDefinition node)
    {
        if (node.Stage is PoseStage.Strike or PoseStage.Windup)
        {
            const string limb = """(?<=[,{])\s*limb:\s*["']?\w+["']?(?=\s*[,}])""";
            int comma = line.IndexOf(',');
            if (Regex.IsMatch(line, limb))
                line = Regex.Replace(line, limb, $" limb: {node.Limb}");
            else if (comma >= 0 && node.Limb != AttackLimb.HandR)
                line = line.Insert(comma, $", limb: {node.Limb}");
        }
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

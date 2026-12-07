using System.Globalization;
using System.Numerics;
using Asswipe.Shared.Animation;

namespace Asswipe.Shared.YAML;

/// <summary>
/// Writes editor-authored prototype YAML to <c>Assets/Prototypes/&lt;folder&gt;/&lt;id&gt;.yml</c> in the source tree (found by
/// walking up to the solution, see <see cref="PoseAuthoring.ResolveSourcePrototypesDirectory"/>) and keeps the copy next to
/// the executable in step, so a restart without a rebuild sees the edit too. Plus the number formatting the hand-written
/// serializers share (invariant culture, no exponent noise).
/// </summary>
public static class PrototypeFileWriter
{
    public static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');

    /// <summary>Writes the file and returns the source-tree path.</summary>
    public static string Save(string folder, string id, string yaml)
    {
        string fileName = PoseAuthoring.SanitizeFileName(id);
        if (fileName.Length == 0)
            throw new ArgumentException($"Id '{id}' has no usable file name characters.");

        string sourceRoot = PoseAuthoring.ResolveSourcePrototypesDirectory();
        string sourcePath = WriteInto(sourceRoot, folder, fileName, yaml);

        string runtimeRoot = Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
        if (Directory.Exists(runtimeRoot) && !string.Equals(Path.GetFullPath(sourceRoot), runtimeRoot, StringComparison.Ordinal))
            WriteInto(runtimeRoot, folder, fileName, yaml);

        return sourcePath;
    }

    private static string WriteInto(string root, string folder, string fileName, string yaml)
    {
        string directory = Path.GetFullPath(Path.Combine(root, folder));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName + ".yml");
        File.WriteAllText(path, yaml);
        return path;
    }

    public static string F(float v)
    {
        string s = (float.IsFinite(v) ? v : 0f).ToString("0.#####", CultureInfo.InvariantCulture);
        return s == "-0" ? "0" : s;
    }
    public static string V(Vector3 v) => $"[{F(v.X)}, {F(v.Y)}, {F(v.Z)}]";
    public static string Q(Quaternion q) => $"[{F(q.X)}, {F(q.Y)}, {F(q.Z)}, {F(q.W)}]";
    public static string Quote(string s) => "\"" + (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

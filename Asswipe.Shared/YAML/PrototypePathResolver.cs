using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Definitions.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.YAML;

public static class PrototypePathResolver
{
    public static string ResolvePath(string prototypeType, string relativeFileName, string contentRoot = "")
    {
        if (string.IsNullOrWhiteSpace(prototypeType))
            throw new ArgumentException("Prototype type is required.", nameof(prototypeType));
        if (string.IsNullOrWhiteSpace(relativeFileName))
            throw new ArgumentException("File name is required.", nameof(relativeFileName));

        string cleanType = prototypeType.Trim().Trim('/', '\\');
        string cleanFile = relativeFileName.Trim().Trim('/', '\\').Replace('\\', '/');

        if (!cleanFile.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) &&
            !cleanFile.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
        {
            cleanFile += ".yml";
        }

        string baseRoot = string.IsNullOrWhiteSpace(contentRoot)
            ? Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes", cleanType)
            : Path.Combine(contentRoot, "Assets", "Prototypes", cleanType);

        string fullBase = Path.GetFullPath(baseRoot);
        string fullTarget = Path.GetFullPath(Path.Combine(fullBase, cleanFile));

        if (!fullTarget.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException($"Prototype path escapes '{fullBase}': {relativeFileName}");

        string? directory = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        return fullTarget;
    }
}


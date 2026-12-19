using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public sealed class MapInfo
{
    [YamlMember(Alias = "format")] public int Format { get; set; } = 1;
    [YamlMember(Alias = "name")] public string Name { get; set; } = string.Empty;
    [YamlMember(Alias = "author")] public string Author { get; set; } = string.Empty;
    [YamlMember(Alias = "description")] public string Description { get; set; } = string.Empty;
    /// <summary>combat (lanes, enemies), sandbox (free roam) or anything a game mode understands.</summary>
    [YamlMember(Alias = "mode")] public string Mode { get; set; } = "combat";
    /// <summary>Characters below this height (relative to the map origin) are respawned. 0 = off.</summary>
    [YamlMember(Alias = "killHeight")] public float KillHeight { get; set; } = -50f;
}


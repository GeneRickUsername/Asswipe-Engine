using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public sealed class MapProp
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "proto")] public string Proto { get; set; } = string.Empty;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    [YamlMember(Alias = "rotation")] public Vector3 Rotation { get; set; }
    [YamlMember(Alias = "scale")] public Vector3 Scale { get; set; } = Vector3.One;
    /// <summary>Component overrides in prototype syntax (<c>- type: Light ...</c>).</summary>
    [YamlMember(Alias = "components")] public List<Dictionary<string, object>> Components { get; set; } = new();
}


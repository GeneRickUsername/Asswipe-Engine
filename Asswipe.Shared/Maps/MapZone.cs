using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public sealed class MapZone
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    [YamlMember(Alias = "yaw")] public float Yaw { get; set; }
    [YamlMember(Alias = "halfExtents")] public Vector3 HalfExtents { get; set; } = new(6f, 4f, 6f);
}


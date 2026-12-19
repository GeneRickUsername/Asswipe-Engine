using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public sealed class MapSpawn
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "kind")] public SpawnKind Kind { get; set; } = SpawnKind.Player;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    /// <summary>Facing in degrees about +Y (0 = +Z).</summary>
    [YamlMember(Alias = "yaw")] public float Yaw { get; set; }
    [YamlMember(Alias = "team")] public int Team { get; set; }
    /// <summary>Entity prototype spawned here. Empty: the game mode's default (players: PlayerCharacter).</summary>
    [YamlMember(Alias = "prototype")] public string Prototype { get; set; } = string.Empty;
}


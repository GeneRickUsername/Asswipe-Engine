using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

/// <summary>
/// A map file (<c>Assets/Maps/*.yml</c>, format 2). Plain YAML in the project's prototype style: camelCase keys, vectors as
/// <c>[x, y, z]</c>, rotations as Euler degrees <c>[pitch, yaw, roll]</c>. Every section is optional, so a format-1 map
/// (only <c>entities:</c>) still loads.
///
/// <list type="bullet">
/// <item><c>meta</c>: name, author, description, game mode, kill height.</item>
/// <item><c>geometry</c>: static boxes (floors, walls, platforms, ramps, cover). The client renders and collides them;
/// the server ray-casts against them.</item>
/// <item><c>lanes</c>: 5-lane combat tracks (a <c>LaneTrack</c> on a transform).</item>
/// <item><c>zones</c>: free-roam boxes where movement opens into 3D tank controls.</item>
/// <item><c>spawns</c>: player, enemy and item spawn points.</item>
/// <item><c>props</c>: any entity prototype placed with a transform and optional component overrides (lights, sun...).</item>
/// <item><c>entities</c>: format-1 entity groups (<c>proto</c> + <c>uid</c> + raw components), spawned as before.</item>
/// </list>
/// </summary>
public sealed class MapDocument
{
    public const int CurrentFormat = 2;

    [YamlMember(Alias = "meta")] public MapInfo Meta { get; set; } = new();
    [YamlMember(Alias = "geometry")] public List<MapBrush> Geometry { get; set; } = new();
    [YamlMember(Alias = "lanes")] public List<MapLane> Lanes { get; set; } = new();
    [YamlMember(Alias = "zones")] public List<MapZone> Zones { get; set; } = new();
    [YamlMember(Alias = "spawns")] public List<MapSpawn> Spawns { get; set; } = new();
    [YamlMember(Alias = "props")] public List<MapProp> Props { get; set; } = new();
    [YamlMember(Alias = "entities")] public List<EntityGroup> Entities { get; set; } = new();

    /// <summary>Number of objects of every kind (UI, tests).</summary>
    [YamlIgnore]
    public int ObjectCount => Geometry.Count + Lanes.Count + Zones.Count + Spawns.Count + Props.Count + Entities.Sum(g => g.Entities.Count);

    public IEnumerable<MapSpawn> SpawnsOf(SpawnKind kind) => Spawns.Where(s => s.Kind == kind);
}



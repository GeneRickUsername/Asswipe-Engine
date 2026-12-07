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

public enum BrushTag : byte
{
    Floor = 0,
    Wall,
    Platform,
    Ramp,
    Cover,
    Trim
}

/// <summary>A static box: <see cref="Size"/> is the full size in its own (rotated) frame, centred on <see cref="Position"/>.</summary>
public sealed class MapBrush
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "tag")] public BrushTag Tag { get; set; } = BrushTag.Floor;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    /// <summary>Euler degrees [pitch, yaw, roll] (same convention as Transform.rotation).</summary>
    [YamlMember(Alias = "rotation")] public Vector3 Rotation { get; set; }
    [YamlMember(Alias = "size")] public Vector3 Size { get; set; } = new(4f, 0.5f, 4f);
    [YamlMember(Alias = "color")] public Vector4 Color { get; set; } = new(0.55f, 0.55f, 0.58f, 1f);
    [YamlMember(Alias = "collide")] public bool Collide { get; set; } = true;
    [YamlMember(Alias = "visible")] public bool Visible { get; set; } = true;

    public Quaternion Orientation => MapMath.Euler(Rotation);
}

public sealed class MapLane
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    /// <summary>Degrees about +Y; the track runs along the rotated +X.</summary>
    [YamlMember(Alias = "yaw")] public float Yaw { get; set; }
    [YamlMember(Alias = "laneCount")] public int LaneCount { get; set; } = 5;
    [YamlMember(Alias = "laneWidth")] public float LaneWidth { get; set; } = 1.6f;
    /// <summary>Half length along the track (m); 0 = endless.</summary>
    [YamlMember(Alias = "halfLength")] public float HalfLength { get; set; }
    /// <summary>The -X end: Block (stop), Arena (walk off into free movement) or Auto (Arena if a zone is just past it).</summary>
    [YamlMember(Alias = "endMin")] public LaneEndMode EndMin { get; set; }
    /// <summary>The +X end, as <see cref="EndMin"/>.</summary>
    [YamlMember(Alias = "endMax")] public LaneEndMode EndMax { get; set; }
}

public sealed class MapZone
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    [YamlMember(Alias = "yaw")] public float Yaw { get; set; }
    [YamlMember(Alias = "halfExtents")] public Vector3 HalfExtents { get; set; } = new(6f, 4f, 6f);
}

public enum SpawnKind : byte
{
    Player = 0,
    Enemy,
    Item
}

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

public static class MapMath
{
    private const float Deg2Rad = MathF.PI / 180f;

    /// <summary>Euler degrees [pitch, yaw, roll] to a rotation, matching QuaternionYamlConverter.</summary>
    public static Quaternion Euler(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(degrees.Y * Deg2Rad, degrees.X * Deg2Rad, degrees.Z * Deg2Rad);

    public static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * Deg2Rad);

    /// <summary>Ray against an oriented box; returns the entry distance and the face normal (world).</summary>
    public static bool RayBox(Vector3 origin, Vector3 dir, Vector3 center, Quaternion rotation, Vector3 halfExtents, float maxDistance, out float distance, out Vector3 normal)
    {
        distance = 0f;
        normal = Vector3.Zero;
        Quaternion inv = Quaternion.Inverse(rotation);
        Vector3 o = Vector3.Transform(origin - center, inv);
        Vector3 d = Vector3.Transform(dir, inv);

        float tMin = 0f, tMax = maxDistance;
        int axis = -1;
        float sign = 0f;
        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z;
            float di = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
            float hi = i == 0 ? halfExtents.X : i == 1 ? halfExtents.Y : halfExtents.Z;
            if (MathF.Abs(di) < 1e-8f)
            {
                if (oi < -hi || oi > hi) return false;
                continue;
            }
            float t1 = (-hi - oi) / di, t2 = (hi - oi) / di;
            float s = -1f;
            if (t1 > t2) { (t1, t2) = (t2, t1); s = 1f; }
            if (t1 > tMin) { tMin = t1; axis = i; sign = s; }
            if (t2 < tMax) tMax = t2;
            if (tMin > tMax) return false;
        }

        if (axis < 0) return false; // origin inside the box
        Vector3 local = axis == 0 ? new Vector3(sign, 0, 0) : axis == 1 ? new Vector3(0, sign, 0) : new Vector3(0, 0, sign);
        normal = Vector3.Transform(local, rotation);
        distance = tMin;
        return true;
    }
}

using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

public enum MapObjectKind : byte
{
    Brush = 0,
    Lane,
    Zone,
    Spawn,
    Prop,
    Entity,
    /// <summary>A character spawned at a spawn point (enemies at load, the player).</summary>
    Spawned
}

/// <summary>
/// On every entity <see cref="MapSystem"/> spawns for the loaded map: which map and which object of the file it came from
/// (the Map Editor selects through it; unloading despawns everything carrying it).
/// </summary>
public struct MapEntityComponent : IComponent
{
    public string MapId;
    public MapObjectKind Kind;
    /// <summary>Index into the document's list for <see cref="Kind"/> (-1 for spawned characters).</summary>
    public int Index;

    public MapEntityComponent() { MapId = string.Empty; Kind = MapObjectKind.Entity; Index = -1; }
}

/// <summary>
/// A static map box (<c>geometry:</c> entry) centred on the entity's Transform. The client builds a coloured cube mesh
/// and a Bepu static for it (MapBrushSystem); the server ray-casts it analytically (MapCollision).
/// </summary>
public struct MapBrushComponent : IComponent
{
    public Vector3 Size;
    public Vector4 Color;
    public bool Collide;
    public bool Visible;
    public BrushTag Tag;

    public MapBrushComponent() { Size = Vector3.One; Color = Vector4.One; Collide = true; Visible = true; Tag = BrushTag.Floor; }
}

/// <summary>A spawn point (<c>spawns:</c> entry) at the entity's Transform; yaw is the Transform's rotation.</summary>
public struct SpawnPointComponent : IComponent
{
    public SpawnKind Kind;
    public int Team;
    public string Prototype;
    public string SpawnId;

    public SpawnPointComponent() { Kind = SpawnKind.Player; Team = 0; Prototype = string.Empty; SpawnId = string.Empty; }
}

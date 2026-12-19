using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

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


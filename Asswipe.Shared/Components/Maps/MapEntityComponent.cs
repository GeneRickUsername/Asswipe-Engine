namespace Asswipe.Shared.Components.Maps;

/// <summary>
/// On every entity <see cref="Asswipe.Shared.Systems.Maps.MapSystem"/> spawns for the loaded map: which map it belongs to and its
/// <c>uid</c> there (unloading despawns everything carrying it).
/// </summary>
public struct MapEntityComponent : IComponent
{
    public string MapId;
    /// <summary>The entity's uid in the map file; 0 for characters spawned at run time.</summary>
    public int Uid;
    /// <summary>The number of the level stamp that brought it, or 0. Two stamps of one level have the same uids.</summary>
    public int Stamp;

    public MapEntityComponent() { MapId = string.Empty; Uid = 0; }
}

namespace Asswipe.Shared.Components.Maps;

/// <summary>The map's own settings (<c>- type: MapInfo</c>, on the map's <c>MapSettings</c> entity).</summary>
public struct MapInfoComponent : IComponent
{
    public string Name;
    public string Author;
    public string Description;
    /// <summary>combat (lanes, enemies), sandbox (free roam) or anything a game mode understands.</summary>
    public string Mode;
    /// <summary>Characters below this height (m) are respawned. 0 = off.</summary>
    public float KillHeight;

    public MapInfoComponent() { Name = string.Empty; Author = string.Empty; Description = string.Empty; Mode = "combat"; KillHeight = -50f; }
}

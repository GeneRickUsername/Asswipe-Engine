namespace Asswipe.Shared.Components.Maps;

/// <summary>An optional readable name for a map entity (the Map Editor shows it); identity is the uid.</summary>
public struct MapNameComponent : IComponent
{
    public string Name;

    public MapNameComponent() { Name = string.Empty; }
}

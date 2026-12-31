namespace Asswipe.Shared.Components.Space;

/// <summary>Opens a second map as a space of its own when the map it is on begins (<c>- type: MapSpace</c>).</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct MapSpaceComponent : IComponent
{
    /// <summary>File name in Assets/Maps.</summary>
    public string Map = string.Empty;

    public MapSpaceComponent() { }
}

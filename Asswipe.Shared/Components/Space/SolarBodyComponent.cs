namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Says which body of the map's solar system something is (<c>- type: SolarBody</c>). On a planet it is that planet's name. On
/// its own it is a moon with ground, which gets a space of its own once someone comes near.
/// </summary>
public struct SolarBodyComponent : IComponent
{
    public string Body = string.Empty;
    /// <summary>The entity prototype that is its ground, for one that isn't a planet itself.</summary>
    public string Ground = string.Empty;

    public SolarBodyComponent() { }
}

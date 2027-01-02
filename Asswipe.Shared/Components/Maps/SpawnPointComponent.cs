using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

/// <summary>
/// A spawn point at the entity's Transform (when <see cref="On"/> is empty) or anchored to a celestial body
/// at (<see cref="Latitude"/>, <see cref="Longitude"/>, <see cref="Height"/> over ground, <see cref="Heading"/>).
/// </summary>
public struct SpawnPointComponent : IComponent
{
    public SpawnKind Kind;
    public int Team;
    /// <summary>Entity prototype spawned here. Empty: the game mode's default (players: PlayerCharacter).</summary>
    public string Prototype;
    /// <summary>Celestial body ID this spawn is locked to (empty = flat Transform position).</summary>
    public string On;
    /// <summary>Planetocentric latitude in degrees (-90..90) when <see cref="On"/> is set.</summary>
    public double Latitude;
    /// <summary>Planetocentric longitude in degrees (-180..180) when <see cref="On"/> is set.</summary>
    public double Longitude;
    /// <summary>Height in metres above the planet ground at (<see cref="Latitude"/>, <see cref="Longitude"/>).</summary>
    public double Height;
    /// <summary>Heading in degrees clockwise from north around the local planet up vector.</summary>
    public float Heading;

    public SpawnPointComponent()
    {
        Kind = SpawnKind.Player;
        Team = 0;
        Prototype = string.Empty;
        On = string.Empty;
        Latitude = 0.0;
        Longitude = 0.0;
        Height = 0.0;
        Heading = 0f;
    }
}

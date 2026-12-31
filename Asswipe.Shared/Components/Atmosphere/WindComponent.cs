using Asswipe.Shared.Data.Atmosphere;

namespace Asswipe.Shared.Components.Atmosphere;

/// <summary>The openings of a ship, station or wormhole that air blows through right now. Everyone works out the wind from them.</summary>
public struct WindComponent : IComponent
{
    public List<WindSource> Openings = [];

    public WindComponent() { }
}

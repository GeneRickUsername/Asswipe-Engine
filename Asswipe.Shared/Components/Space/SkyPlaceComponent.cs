using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Space;

/// <summary>Metres and metres per second in the system axes at Epoch seconds. The root coasts freely.</summary>
public sealed class SkyOrbit
{
    public string Body = "";
    public double Epoch;
    public Vector3D<double> Position, Velocity;
}

/// <summary>
/// Where in a solar system a map lies (<c>- type: SkyPlace</c>, beside the map's settings), and so what its sky shows. +Y is up,
/// +X is east and -Z is north.
/// </summary>
public struct SkyPlaceComponent : IComponent
{
    /// <summary>A solarSystem prototype, and the body in it the map lies on.</summary>
    public string System = "Sol", Body = "Earth";
    /// <summary>Degrees.</summary>
    public double Latitude, Longitude;
    /// <summary>How high over its ground (m). At 0 it lies on it. Any higher, the body is in the sky below.</summary>
    public double Height;
    /// <summary>The time when the map starts, in hours, and how many times faster than real it goes from there.</summary>
    public double Hours, Speed = 1.0;
    /// <summary>How bright the stars are, and how much brighter than real a planet is that is too far off to look like a disc.</summary>
    public float Stars = 1f, Glint = 30f;

    /// <summary>Initial states specific to this map, relative to each body's parent.</summary>
    public List<SkyOrbit>? Orbits;

    public SkyPlaceComponent() { }
}

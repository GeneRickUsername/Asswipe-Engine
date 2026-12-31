using System.Numerics;

namespace Asswipe.Shared.Prototypes.Space;

/// <summary>A star, planet or moon in a <see cref="SolarSystemPrototype"/>. Kilometres, hours and degrees.</summary>
public sealed class SkyBody
{
    public string Id = string.Empty;
    /// <summary>What it goes round. Empty for the one in the middle.</summary>
    public string Around = string.Empty;
    public double Radius = 1000.0;
    /// <summary>The gravitational constant times its mass (km^3/s^2).</summary>
    public double Mu;
    /// <summary>Half the long axis of its path.</summary>
    public double Distance;
    public double Eccentricity, Inclination, Node, Periapsis, MeanAnomaly;
    /// <summary>How long it takes to turn once against the stars. Below 0 it turns backwards, and 0 keeps one face to what it goes round.</summary>
    public double Turn;
    /// <summary>How far its axis leans, and which way.</summary>
    public double Tilt, TiltToward;
    /// <summary>Which side faces longitude 0 at time 0.</summary>
    public double Facing;
    public Vector3 Color = new(0.5f);
    /// <summary>It shines by itself.</summary>
    public bool Star;
}

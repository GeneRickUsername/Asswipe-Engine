using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>A world that pulls toward its center, less the farther away: a quarter at twice the distance.</summary>
/// <param name="Strength">At its surface, in g.</param>
/// <param name="Slot">The space it is in. It pulls on nothing in others.</param>
/// <param name="Reach">How far from the center it pulls (m).</param>
/// <param name="Radius">From its center to its surface (m). 0 pulls the same everywhere.</param>
public readonly record struct GravityPlanet(Vector3D<double> Center, float Strength, double Reach, int Slot = 0, double Radius = 0.0)
{
    /// <summary>The pull (g) this far from the center. Under the surface less and less of the world is below.</summary>
    public double At(double distance) => Radius <= 0.0 ? Strength : distance < Radius ? Strength * distance / Radius : Strength * (Radius / distance) * (Radius / distance);
}

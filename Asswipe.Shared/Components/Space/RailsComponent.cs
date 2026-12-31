using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Moves a space along a formula instead of its engines (beside its <see cref="ShipComponent"/>): a moon, a satellite, or a ship that coasts. Everyone
/// works out where it is from the clock, so it is never sent again.
/// </summary>
public struct RailsComponent : IComponent
{
    /// <summary>What it goes around, or, without <see cref="Mu"/>, the body it is.</summary>
    public string Body = string.Empty;
    /// <summary>Where it was at the time <see cref="Since"/> in the sky, from the middle of the body, in the system's axes.</summary>
    public Vector3D<double> Position, Velocity;
    public double Mu, Since;
    /// <summary>From its own axes to the system's, then.</summary>
    public double TurnX, TurnY, TurnZ, TurnW = 1.0;
    /// <summary>Its engines took over.</summary>
    public bool Left;
    /// <summary>It is a ship that coasts, and what it runs into stops it.</summary>
    public bool Coasts;

    public RailsComponent() { }

    public readonly bool Orbits => Mu > 0.0;
    public readonly Orbit Orbit => new(Position, Velocity, Mu, Since);

    public Quaternion<double> Turn
    {
        readonly get => new(TurnX, TurnY, TurnZ, TurnW);
        set => (TurnX, TurnY, TurnZ, TurnW) = (value.X, value.Y, value.Z, value.W);
    }
}

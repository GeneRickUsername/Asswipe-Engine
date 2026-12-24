using System.Numerics;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Makes a space a ship (<c>- type: Ship</c>, beside its map's settings): it lies in another space and moves through it, while
/// everything aboard stays still in its own coordinates. See <see cref="ShipMotion"/>.
/// </summary>
public struct ShipComponent : IComponent
{
    /// <summary>The space it flies in.</summary>
    public int Around;
    /// <summary>The box round its hull, from the middle of its map (m). Whoever is in it is aboard.</summary>
    public Vector3 HullCenter, HullSize = new(10f);

    // How it moved at the moment Since (s, on the clock everyone shares).
    public Vector3D<double> Position, Velocity;
    public double TurnX, TurnY, TurnZ, TurnW = 1.0;
    public Vector3 Turning, Push, Fall, Held;
    public double Since;

    public ShipComponent() { }

    public readonly ShipHull Hull => new(HullCenter, HullSize * 0.5f);

    public readonly Vector3 Felt => Push + Held;

    public ShipMotion Motion
    {
        readonly get => new(Position, new Quaternion<double>(TurnX, TurnY, TurnZ, TurnW), Velocity, Turning, Push, Fall, Held);
        set
        {
            (Position, Velocity, Turning, Push, Fall, Held) = (value.Position, value.Velocity, value.Turning, value.Push, value.Fall, value.Held);
            (TurnX, TurnY, TurnZ, TurnW) = (value.Rotation.X, value.Rotation.Y, value.Rotation.Z, value.Rotation.W);
        }
    }
}

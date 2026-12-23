using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// How a ship moves in the space around it, from a moment on. Everyone works out where it is now from the same numbers, so they
/// only have to be sent when something about them changes.
/// </summary>
/// <param name="Position">Its middle, from the middle of the space around it (m).</param>
/// <param name="Rotation">From its own axes to those of the space around it.</param>
/// <param name="Velocity">In the space around it (m/s).</param>
/// <param name="Turning">About its own axes (radians a second).</param>
/// <param name="Push">What the engines do, along its own axes (m/s^2).</param>
public readonly record struct ShipMotion(Vector3D<double> Position, Quaternion<double> Rotation, Vector3D<double> Velocity, Vector3 Turning, Vector3 Push)
{
    /// <summary>The same, some seconds later. A ship that pushes while it turns flies a curve, which only comes out right in short steps.</summary>
    public ShipMotion After(double seconds)
    {
        if (seconds <= 0.0) return this;
        var turned = Turned(seconds);
        var push = Vector3D.Transform(Push.ToDouble(), Turned(seconds * 0.5));
        return this with { Position = Position + Velocity * seconds + push * (0.5 * seconds * seconds), Rotation = turned, Velocity = Velocity + push * seconds };
    }

    private Quaternion<double> Turned(double seconds)
    {
        double rate = Turning.ToDouble().Length;
        return rate < 1e-9 ? Rotation : Quaternion<double>.Normalize(Rotation * Quaternion<double>.CreateFromAxisAngle(Turning.ToDouble() / rate, rate * seconds));
    }

    /// <summary>How fast a point of the ship moves in the space around it.</summary>
    /// <param name="from">The point, from the ship's middle, in its own axes.</param>
    public Vector3D<double> VelocityAt(in Vector3D<double> from) => Velocity + Vector3D.Transform(Vector3D.Cross(Turning.ToDouble(), from), Rotation);

    /// <summary>What the crew feels of the engines (g, in the ship's axes): a pull the other way, and never more than <paramref name="most"/>.</summary>
    public Vector3 Felt(float most)
    {
        Vector3 pull = -Push / Gravity;
        float strength = pull.Length();
        return strength > most ? pull * (most / strength) : pull;
    }

    /// <summary>One g (m/s^2).</summary>
    public const float Gravity = 9.81f;
}

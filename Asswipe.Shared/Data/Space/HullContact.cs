using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>What solid things leave of a ship's movement during one step.</summary>
/// <param name="velocity">How it would move without them (m/s).</param>
/// <param name="pull">What its engines and gravity do together (m/s^2).</param>
public struct HullContact(Vector3D<double> velocity, Vector3D<double> pull)
{
    private double _pressed;

    public Vector3D<double> Velocity { get; private set; } = velocity;
    /// <summary>What is left of the engines and gravity (m/s^2).</summary>
    public Vector3D<double> Pull { get; private set; } = pull;
    /// <summary>Something was in the way.</summary>
    public bool Hit { get; private set; }

    /// <summary>Something solid with this normal is right there.</summary>
    public void Against(in Vector3D<double> normal)
    {
        double into = Vector3D.Dot(Velocity, normal);
        if (into >= -1e-9) return;
        Hit = true;
        Velocity -= normal * into;
        double presses = -Vector3D.Dot(Pull, normal);
        if (presses <= 0.0) return;
        Pull += normal * presses;
        _pressed = Math.Max(_pressed, presses);
    }

    /// <summary>What presses against something doesn't slide freely.</summary>
    /// <param name="grip">How much of what presses holds it.</param>
    public void Rub(double grip, double seconds)
    {
        double holds = grip * _pressed, speed = Velocity.Length;
        if (holds <= 0.0) return;
        if (speed <= holds * seconds) { (Velocity, Pull) = (default, default); return; }
        var way = Velocity / speed;
        Velocity -= way * (holds * seconds);
        Pull -= way * holds;
    }
}

using System.Numerics;

namespace Asswipe.Shared.Data.Movement;

/// <summary>How a floating body moves: its center of mass goes straight on, and it turns about it.</summary>
/// <param name="Velocity">Of the center of mass (m/s).</param>
/// <param name="Spin">Radians a second, along world axes.</param>
public readonly record struct FloatMotion(Vector3 Velocity, Vector3 Spin)
{
    /// <summary>A push on the body somewhere other than its middle also turns it.</summary>
    /// <param name="from">Where, from the center of mass (m).</param>
    /// <param name="change">The speed it would give at the center (m/s).</param>
    /// <param name="gyration">How far out the body's mass is on average (m).</param>
    public FloatMotion Pushed(Vector3 from, Vector3 change, float gyration) =>
        new(Velocity + change, Spin + Vector3.Cross(from, change) / (gyration * gyration));

    /// <summary>How fast a point of the body moves.</summary>
    public Vector3 At(Vector3 from) => Velocity + Vector3.Cross(Spin, from);

    /// <summary>A point of the body meets something that doesn't move.</summary>
    /// <param name="bounce">The share of the speed into it that comes back.</param>
    public FloatMotion Bounced(Vector3 from, Vector3 normal, float bounce, float gyration)
    {
        float into = -Vector3.Dot(At(from), normal);
        if (into <= 0f) return this;
        float arm = Vector3.Cross(from, normal).LengthSquared() / (gyration * gyration);
        return Pushed(from, normal * (into * (1f + bounce) / (1f + arm)), gyration);
    }

    /// <summary>Hands that hold on to something, or push along it.</summary>
    /// <param name="wanted">The speed they bring it to (m/s).</param>
    public FloatMotion Held(Vector3 wanted, float speedStep, float spinStep) => Held(wanted, Vector3.Zero, speedStep, spinStep);

    /// <summary>Hands that also turn the body.</summary>
    /// <param name="spin">The spin they bring it to (radians a second).</param>
    public FloatMotion Held(Vector3 wanted, Vector3 spin, float speedStep, float spinStep) => new(Toward(Velocity, wanted, speedStep), Toward(Spin, spin, spinStep));

    private static Vector3 Toward(Vector3 now, Vector3 wanted, float step)
    {
        Vector3 way = wanted - now;
        float length = way.Length();
        return length <= step || length < 1e-6f ? wanted : now + way * (step / length);
    }
}

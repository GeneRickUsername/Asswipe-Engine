using System.Numerics;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>Finds what a car runs into: people and things, which are upright capsules to it. All in the coordinates of its grid.</summary>
public sealed class CarStrike
{
    /// <param name="Normal">Out of the car.</param>
    /// <param name="Depth">How far (m) it is into the car.</param>
    /// <param name="Closing">How fast (m/s) the two come together.</param>
    public readonly record struct Contact(Vector3 Normal, float Depth, float Closing);

    /// <summary>How far apart (m) the points of a body are that are looked at.</summary>
    private const float Every = 0.3f;

    private readonly List<(Vector3 Min, Vector3 Max)> _boxes;
    private readonly Vector3 _min = new(float.PositiveInfinity), _max = new(float.NegativeInfinity);

    public CarStrike(CarLayout car, CarRulesPrototype rules)
    {
        _boxes = [.. car.Boxes];
        foreach (var wheel in car.Wheels)
        {
            // About as far down as it hangs with the weight of the car on it.
            Vector3 at = wheel.At - Vector3.UnitY * (wheel.Sprung ? rules.SprungDrop : rules.RigidDrop) * 0.5f;
            Vector3 along = Vector3.Abs(wheel.Axis), half = along * (rules.WheelWidth * 0.5f) + (Vector3.One - along) * rules.WheelRadius;
            _boxes.Add((at - half, at + half));
        }
        foreach (var (min, max) in _boxes) (_min, _max) = (Vector3.Min(_min, min), Vector3.Max(_max, max));
    }

    /// <param name="feet">The lowest point of the body.</param>
    /// <param name="moves">How it moves past the car (m/s).</param>
    /// <param name="dt">Seconds it has moved that way since the last look.</param>
    /// <returns>The hardest hit, or null.</returns>
    public Contact? Find(Vector3 feet, Vector3 up, Vector3 moves, float radius, float height, float dt)
    {
        Contact? hardest = null;
        int points = Math.Max(1, (int)MathF.Ceiling((height - 2f * radius) / Every) + 1);
        for (int i = 0; i < points; i++)
        {
            Vector3 at = feet + up * (radius + (points > 1 ? (height - 2f * radius) * i / (points - 1) : 0f));
            if (Vector3.Distance(at, Vector3.Clamp(at, _min, _max)) >= radius) continue;
            foreach (var (min, max) in _boxes)
            {
                Vector3 off = at - Vector3.Clamp(at, min, max);
                if (off.Length() >= radius) continue;
                // It came in from where it was before: at speed it can be past the middle already.
                Vector3 before = at - moves * dt, side = before - Vector3.Clamp(before, min, max);
                Vector3 normal = side.Length() > 1e-4f ? Vector3.Normalize(side) : off.Length() > 1e-4f ? Vector3.Normalize(off) : Nearest(at, min, max);
                float depth = off.Length() > 1e-4f ? radius - off.Length() : radius + Out(at, normal, min, max);
                float closing = -Vector3.Dot(moves, normal);
                if (hardest is not { } h || closing * dt + depth > h.Closing * dt + h.Depth) hardest = new Contact(normal, depth, closing);
            }
        }
        return hardest;
    }

    private static Vector3 Nearest(Vector3 at, Vector3 min, Vector3 max)
    {
        var (best, way) = (float.PositiveInfinity, Vector3.UnitY);
        for (int i = 0; i < 3; i++)
        {
            var axis = Vector3.Zero;
            axis[i] = 1f;
            if (max[i] - at[i] < best) (best, way) = (max[i] - at[i], axis);
            if (at[i] - min[i] < best) (best, way) = (at[i] - min[i], -axis);
        }
        return way;
    }

    /// <summary>How far it is out of a box from inside, one way.</summary>
    private static float Out(Vector3 at, Vector3 way, Vector3 min, Vector3 max)
    {
        float far = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
            if (MathF.Abs(way[i]) > 1e-5f) far = MathF.Min(far, ((way[i] > 0f ? max[i] : min[i]) - at[i]) / way[i]);
        return MathF.Max(0f, far);
    }

    /// <summary>What a hit does to the speed (m/s) of both, along its normal.</summary>
    /// <param name="throws">How much of the speed they come apart with again.</param>
    public static (float Struck, float Car) Split(float closing, float struck, float car, float throws)
    {
        float push = MathF.Max(0f, closing) * (1f + throws) * struck * car / (struck + car);
        return (push / struck, push / car);
    }
}

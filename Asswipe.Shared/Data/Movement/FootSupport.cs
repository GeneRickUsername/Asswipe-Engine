using System.Numerics;

namespace Asswipe.Shared.Data.Movement;

/// <summary>
/// The ground a body stands on: the area between its feet, however many there are. One foot is a point, two are a line, and
/// more are the shape around all of them. Points lie on the ground, in metres across it.
/// </summary>
public static class FootSupport
{
    /// <summary>How far a point is outside the area (m). 0 inside it, and endless without any feet.</summary>
    public static float Outside(Vector2 point, IReadOnlyList<Vector2> feet)
    {
        var around = Around(feet);
        if (around.Count == 0) return float.PositiveInfinity;
        if (around.Count == 1) return Vector2.Distance(point, around[0]);
        bool inside = around.Count > 2;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < around.Count; i++)
        {
            Vector2 a = around[i], b = around[(i + 1) % around.Count];
            nearest = MathF.Min(nearest, ToLine(point, a, b));
            inside &= Turn(a, b, point) >= 0f;
        }
        return inside ? 0f : nearest;
    }

    /// <summary>Whether a foot can be lifted while the others still hold the body up.</summary>
    /// <param name="point">What has to stay over the others.</param>
    /// <param name="soles">How far outside it may be: half the length of a foot.</param>
    public static bool CanLift(Vector2 point, IReadOnlyList<Vector2> feet, int foot, float soles) =>
        Outside(point, feet.Where((_, i) => i != foot).ToList()) <= soles;

    /// <summary>The feet at the corners of the area, one after another round it.</summary>
    public static List<Vector2> Around(IReadOnlyList<Vector2> feet)
    {
        var points = feet.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (points.Count < 3) return points;
        var around = new List<Vector2>();
        // Along one side and back along the other, leaving out every point that would dent it.
        for (int side = 0; side < 2; side++)
        {
            int start = around.Count;
            foreach (var p in points)
            {
                while (around.Count >= start + 2 && Turn(around[^2], around[^1], p) <= 0f) around.RemoveAt(around.Count - 1);
                around.Add(p);
            }
            around.RemoveAt(around.Count - 1);
            points.Reverse();
        }
        return around;
    }

    /// <summary>Above 0 when c lies to the left of the way from a to b.</summary>
    private static float Turn(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static float ToLine(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 along = b - a;
        float t = along.LengthSquared() > 1e-8f ? Math.Clamp(Vector2.Dot(p - a, along) / along.LengthSquared(), 0f, 1f) : 0f;
        return Vector2.Distance(p, a + along * t);
    }
}

using System.Numerics;
using Asswipe.Shared.Prototypes.Space;

namespace Asswipe.Shared.Data.Space;

/// <summary>Something in the sky as a map sees it.</summary>
/// <param name="Direction">Toward it, in the map's axes.</param>
/// <param name="Distance">To its middle (m).</param>
/// <param name="Turned">From its own axes to the map's.</param>
/// <param name="Home">The map lies on it, so it is under the floor and not in the sky.</param>
public readonly record struct SkySight(SkyBody Body, Vector3 Direction, double Distance, Quaternion Turned, bool Home = false)
{
    /// <summary>How much of a star still shows from a place when something is in the way: 1 is all of it. The sky shader does the same.</summary>
    /// <param name="star">Toward the star from the place, and how wide half of it looks (radians).</param>
    /// <param name="blocker">Toward the middle of what may be in the way, in any unit.</param>
    /// <param name="radius">How big that is, in the same unit.</param>
    public static float Unblocked(Vector3 star, float starRadius, Vector3 blocker, float radius)
    {
        float distance = blocker.Length();
        if (distance <= radius) return 0f;
        Vector3 toward = blocker / distance;
        if (Vector3.Dot(toward, star) <= 0f) return 1f;
        // Between touching from outside and covering all it can.
        float apart = MathF.Asin(MathF.Min(1f, Vector3.Cross(toward, star).Length())), wide = MathF.Asin(radius / distance);
        float shows = Math.Clamp((apart - MathF.Abs(wide - starRadius)) / (2f * MathF.Min(wide, starRadius)), 0f, 1f);
        float most = MathF.Min(1f, wide * wide / (starRadius * starRadius));
        return 1f - most * (1f - shows * shows * (3f - 2f * shows));
    }

    /// <summary>Half of how wide it looks (radians).</summary>
    public double Radius => Math.Asin(Math.Min(1.0, Body.Radius * 1000.0 / Distance));
}

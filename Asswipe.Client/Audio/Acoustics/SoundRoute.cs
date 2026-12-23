using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>
/// The way a sound takes to the listener: straight, or through a wormhole. Then the near mouth is what is heard, in the
/// listener's room, as loud as something that far away: <see cref="From"/>, with everything scaled by <see cref="Scale"/>.
/// </summary>
/// <param name="Distance">Metres it sounds away (<see cref="Wormhole.Seems"/>).</param>
/// <param name="Reference">Metres from <see cref="From"/> at which it has gain 1.</param>
/// <param name="After">Metres it still travels past the far mouth.</param>
/// <param name="Exit">Where on the far mouth it goes in.</param>
public readonly record struct SoundRoute(Wormhole? Hole, float Distance, Vector3 From, float Reference, float Scale, float After, Vector3 Exit)
{
    /// <summary>How far off a mouth's surface (m) its sound is, so that a floor through its middle doesn't get in the way.</summary>
    private const float Lift = 0.1f;

    public static SoundRoute Find(IReadOnlyList<Wormhole> holes, Vector3 listener, Vector3 source, float reference)
    {
        double distance = Wormhole.Apparent(holes, listener.ToDouble(), source.ToDouble(), out var through);
        if (through is not { } hole) return new(null, (float)distance, source, reference, 1f, 0f, source);
        float radius = (float)hole.Radius, seems = (float)distance, after = 0f;
        double inside = hole.Length;
        Vector3 near, exit;
        // Someone in the throat hears the far end of it, and what is in the throat is heard from the near mouth.
        if (WormholeThroat.Holds(hole, listener.ToDouble()))
        {
            near = End(hole, listener, hole.Length);
            inside -= WormholeThroat.At(hole, listener.ToDouble()).Depth;
        }
        else near = Surface(hole.Near.Center, listener, radius, out _);
        bool within = WormholeThroat.Holds(hole, source.ToDouble());
        if (within)
        {
            exit = End(hole, source, 0.0);
            inside = after = (float)WormholeThroat.At(hole, source.ToDouble()).Depth;
        }
        else exit = Surface(hole.Far.Center, source, radius, out after);
        float there = reference / (float)hole.Spread(Math.Max(0.0, inside), within ? 0.0 : after);
        float scale = reference / MathF.Max(seems, reference) * MathF.Max(Vector3.Distance(listener, near), there) / there;
        return new(hole, seems, near, there, scale, after, exit);
    }

    /// <summary>The spot at an end of the throat straight ahead of a point in it.</summary>
    private static Vector3 End(in Wormhole hole, Vector3 point, double depth) => WormholeThroat.PointAt(hole, WormholeThroat.At(hole, point.ToDouble()) with { Depth = depth }).ToFloat();

    /// <summary>The spot on a mouth that faces a point, and how far the point is from it.</summary>
    private static Vector3 Surface(in Vector3D<double> center, Vector3 point, float radius, out float distance)
    {
        Vector3 middle = center.ToFloat(), toward = point - middle;
        float length = toward.Length();
        distance = MathF.Max(0f, length - radius);
        return middle + (length > 1e-3f ? toward / length : Vector3.UnitY) * MathF.Min(radius + Lift, length);
    }
}

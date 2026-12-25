using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Items;

/// <summary>Works out where a thing comes to lie that is knocked away. It flies there in a curve: see <see cref="Components.Inventory.FloorItemComponent"/>.</summary>
public sealed class TossSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;

    /// <summary>Seconds of a step along the way, and how long it can fly.</summary>
    private const float Step = 0.05f, Longest = 3f;
    /// <summary>How far (m) from what it hits it stays, and how much of its speed it keeps there.</summary>
    private const float Off = 0.1f, Keeps = 0.25f;
    /// <summary>It starts this far (m) over where it lay.</summary>
    private const float Over = 0.15f;

    /// <param name="past">A space it doesn't hit: that of the car that knocked it away.</param>
    /// <returns>Where it lands, and how fast it goes up at first (m/s). Null where nothing pulls it down.</returns>
    public (Landing To, float Rise)? Fly(Vector3D<double> from, Vector3 velocity, int past)
    {
        Vector3 pull = _gravity.At(from) * TurningFrame.Gravity, up = _gravity.UpAt(from);
        if (pull.Length() < 0.1f || Core.WorldQuery is not ShipWorldQuery world) return null;
        float rise = MathF.Max(0f, Vector3.Dot(velocity, up));
        var at = from + (up * Over).ToDouble();
        for (float t = 0f; t < Longest; t += Step)
        {
            velocity += pull * Step;
            float far = velocity.Length() * Step;
            if (far < 1e-4f) continue;
            Vector3 way = Vector3.Normalize(velocity);
            if (!world.RaycastFor(past, at, way, far + Off, out var hit)) { at += (way * far).ToDouble(); continue; }
            var there = at + (way * hit.Distance).ToDouble();
            if (Vector3.Dot(hit.Normal, up) > 0.5f) return (new Landing(there, up), Reach(from, there, up, rise, pull.Length()));
            at += (way * MathF.Max(0f, hit.Distance - Off)).ToDouble();
            velocity = (velocity - 2f * Vector3.Dot(velocity, hit.Normal) * hit.Normal) * Keeps;
        }
        // Over the edge of something deep.
        return null;
    }

    /// <summary>Fast enough to get up to where it lands.</summary>
    private static float Reach(Vector3D<double> from, Vector3D<double> to, Vector3 up, float rise, float pull) =>
        MathF.Max(rise, MathF.Sqrt(2f * pull * MathF.Max(0f, Vector3.Dot((to - from).ToFloat(), up) + 0.05f)));
}

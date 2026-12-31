using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>
/// What someone aboard feels of how a place itself moves. Everything aboard counts as standing still, so the engines and the spin
/// come back as pushes the other way.
/// </summary>
/// <param name="Push">How the place speeds up, along its own axes (m/s^2).</param>
/// <param name="Spin">How it turns about its middle (radians a second).</param>
/// <param name="Most">The most of it that is felt (g).</param>
/// <param name="MostSpeed">What falls faster than this (m/s) because of it isn't sped up any more, so that nothing goes through a wall.</param>
public readonly record struct TurningFrame(Vector3 Push, Vector3 Spin, float Most = float.PositiveInfinity, float MostSpeed = float.PositiveInfinity)
{
    /// <summary>One g (m/s^2).</summary>
    public const float Gravity = 9.81f;

    /// <summary>One turn a minute, in radians a second.</summary>
    public const float TurnPerMinute = MathF.Tau / 60f;

    /// <summary>The pull (g) on something that stands still aboard. A spin pulls outward, more so farther from its axis.</summary>
    /// <param name="from">From the middle of the place (m).</param>
    public Vector3 PullAt(in Vector3D<double> from)
    {
        var spin = Spin.ToDouble();
        return Limit((-Push.ToDouble() - Vector3D.Cross(spin, Vector3D.Cross(spin, from))).ToFloat() / Gravity);
    }

    /// <summary>The push to the side (m/s^2) on something that moves aboard. It is why throws curve on a spinning station.</summary>
    public Vector3 Drift(Vector3 velocity) => Limit(-2f * Vector3.Cross(Spin, velocity) / Gravity) * Gravity;

    private Vector3 Limit(Vector3 pull) => pull.Length() is var strength && strength > Most ? pull * (Most / strength) : pull;
}

using System.Numerics;
using Asswipe.Shared.Prototypes.Spills;

namespace Asswipe.Client.Graphics.Globs;

/// <summary>
/// The soft spring of one patch: it spreads out to its size, swells when liquid lands in it, and its middle trails behind
/// when what it lies on speeds up.
/// </summary>
public sealed class GlobWobble(float radius, float depth)
{
    private const float LongestStep = 1f / 60f;

    private float _radius = radius, _swell, _swelling;
    private Vector3 _trail, _trailing;

    public float Radius => _radius * (1f + _swell);
    public float Depth { get; private set; } = depth;
    public Vector3 Trail => _trail;

    /// <summary><paramref name="share"/>: how much of it is new.</summary>
    public void Splash(float share, SpillLookPrototype look) => _swelling += share * look.Splash;

    public void Step(float radius, float depth, Vector3 speedingUp, float dt, SpillLookPrototype look)
    {
        float closer = 1f - MathF.Exp(-dt / MathF.Max(0.05f, look.SpreadTime));
        _radius += (radius - _radius) * closer;
        Depth += (depth - Depth) * closer;

        float rate = look.WobbleRate * MathF.Tau, damping = 2f * look.WobbleDamping * rate;
        int steps = Math.Max(1, (int)MathF.Ceiling(dt / LongestStep));
        float h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            _swelling += (-rate * rate * _swell - damping * _swelling) * h;
            _swell = Math.Clamp(_swell + _swelling * h, -look.MostSwell, look.MostSwell);
            _trailing += (-rate * rate * _trail - damping * _trailing - speedingUp) * h;
            _trail += _trailing * h;
            if (_trail.Length() is var far && far > look.MostTrail)
            {
                _trail *= look.MostTrail / far;
                _trailing = Vector3.Zero;
            }
        }
    }
}

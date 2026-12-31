using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>How far a bow's string is back. Held, it is where the fingers are; let go, it springs back past its place and hums until it is still.</summary>
public sealed class BowString
{
    public float Pull { get; private set; }
    private float _speed;

    public void Hold(float pull)
    {
        Pull = pull;
        _speed = 0f;
    }

    public void Relax(WeaponBow bow, float dt)
    {
        const int steps = 4;
        float w = MathF.Tau * bow.SnapFrequency, h = MathF.Min(dt, 0.05f) / steps;
        for (int i = 0; i < steps; i++)
        {
            _speed += (-w * w * Pull - 2f * bow.SnapDamping * w * _speed) * h;
            Pull += _speed * h;
        }
        if (MathF.Abs(Pull) < 1e-4f && MathF.Abs(_speed) < 1e-3f) Pull = _speed = 0f;
    }
}

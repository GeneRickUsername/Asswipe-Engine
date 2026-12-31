using System.Numerics;

namespace Asswipe.Shared.Engine;

public struct SecondOrderDynamics
{
    private Vector3 xp; // previous input
    private Vector3 y, yd; // state variables
    private float _w, _z, _d, k1, k2, k3; // dynamic constants

    public SecondOrderDynamics(float f, float z, float r, Vector3 x0)
    {
        // compute constants
        _w = 2 * MathF.PI * f;
        _z = z;
        _d = _w * MathF.Sqrt(MathF.Abs(z * z - 1));
        k1 = z / (MathF.PI * f);
        k2 = 1 / (_w * _w);
        k3 = r * z / _w;
        // initialize variables
        xp = x0;
        y = x0;
        yd = new(0);
    }

    /// <summary>The current output.</summary>
    public readonly Vector3 Value => y;
    /// <summary>The current output's velocity.</summary>
    public readonly Vector3 Velocity => yd;

    /// <summary>A velocity kick: the state's velocity jumps by <paramref name="deltaV"/> and the system carries on from there.</summary>
    public void Kick(Vector3 deltaV) => yd += deltaV;

    /// <summary>What it counts from moved: the same state, measured from there.</summary>
    public void Shift(Vector3 by) { xp += by; y += by; }

    /// <summary>Back to rest at <paramref name="at"/>.</summary>
    public void Reset(Vector3 at) { xp = at; y = at; yd = Vector3.Zero; }

    public Vector3 Update(float T, Vector3 x, Vector3? xd = null)
    {
        // estimate velocity
        if (xd is not { })
        {
            xd = (x - xp) / T;
            xp = x;
        }
        float k1_stable, k2_stable;
        if (_w * T < _z) // clamp k2 to guarantee stability without jitter
        {
            k1_stable = k1;
            k2_stable = MathF.Max(MathF.Max(k2, T * T / 2 + T * k1 / 2), T * k1);
        }
        else // use pole mathcing when the system is very fast
        {
            float t1 = MathF.Exp(-_z * _w * T);
            float alpha = 2 * t1 * (_z <= 1 ? MathF.Cos(T * _d) : MathF.Cosh(T * _d));
            float beta = t1 * t1;
            float t2 = T / (1 + beta - alpha);
            k1_stable = (1 - beta) * t2;
            k2_stable = T * t2;
        }
        y = y + T * yd; // Integrate position by velocity
        yd = yd + T * (x + k3 * xd.Value - y - k1_stable * yd) / k2_stable;  // integrate velocity by acceleration
        return y;
    }

    public Vector3 OldUpdate(float T, Vector3 x, Vector3? xd = null)
    {
        // estimate velocity
        if (xd is not { })
        {
            xd = (x - xp) / T;
            xp = x;
        }
        float k2_stable = MathF.Max(MathF.Max(k2, T * T / 2 + T * k1 / 2), T * k1); // clamp k2 to guarantee stability
        y = y + T * yd; // Integrate position by velocity
        yd = yd + T * (x + k3 * xd.Value - y - k1 * yd) / k2_stable;  // integrate velocity by acceleration
        return y;
    }
}

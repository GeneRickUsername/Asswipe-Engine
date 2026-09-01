using System.Numerics;

namespace Asswipe.Engine;

public struct SecondOrderDynamics
{
    private Vector3 xp; // previous input
    private Vector3 y, yd; // state variables
    private float k1, k2, k3; // dynamic constants

    public SecondOrderDynamics(float f, float z, float r, Vector3 x0)
    {
        // compute constants
        k1 = z / (MathF.PI * f);
        k2 = 1 / ((2 * MathF.PI * f) * (2 * MathF.PI * f));
        k3 = r * z / (2 * MathF.PI * f);
        // initialize variables
        xp = x0;
        y = x0;
        yd = new(0);
    }

    public Vector3 Update(float T, Vector3 x, Vector3? xd = null)
    {
        // estimate velocity
        if (xd is not { })
        {
            xd = (x - xp) / T;
            xp = x;
        }
        float k2_stable = MathF.Max(MathF.Max(k2, T*T/2 +T*k1/2), T*k1); // clamp k2 to guarantee stability without jitter
        y = y + T * yd; // Integrate position by velocity
        yd = yd + T * (x + k3*xd.Value - y - k1*yd) / k2_stable;  // integrate velocity by acceleration
        return y;
    }
}    
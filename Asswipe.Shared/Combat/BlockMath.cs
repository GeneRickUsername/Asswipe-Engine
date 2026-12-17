using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Small geometry shared by the block and the parry.</summary>
public static class BlockMath
{
    /// <summary>The closest points between segments p0-p1 and q0-q1: <paramref name="onP"/> on the first,
    /// <paramref name="onQ"/> on the second.</summary>
    public static void ClosestPoints(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1, out Vector3 onP, out Vector3 onQ)
    {
        Vector3 d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-9f && e <= 1e-9f) { onP = p0; onQ = q0; return; }
        if (a <= 1e-9f) { s = 0f; t = Math.Clamp(f / e, 0f, 1f); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-9f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
                else if (t > 1f) { t = 1f; s = Math.Clamp((b - c) / a, 0f, 1f); }
            }
        }
        onP = p0 + d1 * s;
        onQ = q0 + d2 * t;
    }

    /// <summary>The band a blow coming in at <paramref name="height"/> (m above the defender's feet) is in.</summary>
    public static AttackHeight BandOf(float height, float lowBelow, float highAbove) =>
        height < lowBelow ? AttackHeight.Low : height >= highAbove ? AttackHeight.High : AttackHeight.Mid;
}

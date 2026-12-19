namespace Asswipe.Shared.Animation;

public static class PoseEasing
{
    public static float Evaluate(in PoseBlendSettings s, float t)
    {
        if (!float.IsFinite(t)) return 0f;
        t = Math.Clamp(t, 0f, 1f);

        switch (s.Curve)
        {
            case PoseBlendCurve.Linear:
                return t;
            case PoseBlendCurve.SmootherStep:
                return t * t * t * (t * (t * 6f - 15f) + 10f);
            case PoseBlendCurve.Hermite:
                return Hermite(t, s.TangentIn, s.TangentOut);
            case PoseBlendCurve.SineInOut:
                return 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
            case PoseBlendCurve.EaseIn:
                return t * t * t;
            case PoseBlendCurve.EaseOut:
            {
                float u = 1f - t;
                return 1f - u * u * u;
            }
            case PoseBlendCurve.BackOut:
            {
                float c = float.IsFinite(s.Overshoot) ? s.Overshoot : 1.70158f;
                float u = t - 1f;
                return 1f + (c + 1f) * u * u * u + c * u * u;
            }
            case PoseBlendCurve.SmoothStep:
            case PoseBlendCurve.CatmullRom:
            case PoseBlendCurve.Spring:
            default:
                return t * t * (3f - 2f * t);
        }
    }

    /// <summary>Cubic Hermite from 0 to 1 with end slopes <paramref name="m0"/> and <paramref name="m1"/>.</summary>
    public static float Hermite(float t, float m0, float m1)
    {
        float t2 = t * t, t3 = t2 * t;
        return (t3 - 2f * t2 + t) * m0 + (-2f * t3 + 3f * t2) + (t3 - t2) * m1;
    }

    /// <summary>
    /// Uniform Catmull-Rom basis weights for p0..p3 at t (the curve runs from p1 to p2). They sum to 1; w0 and w3 are
    /// negative, which is what carries velocity through the keys.
    /// </summary>
    public static void CatmullRomWeights(float t, out float w0, out float w1, out float w2, out float w3)
    {
        float t2 = t * t, t3 = t2 * t;
        w0 = 0.5f * (-t3 + 2f * t2 - t);
        w1 = 0.5f * (3f * t3 - 5f * t2 + 2f);
        w2 = 0.5f * (-3f * t3 + 4f * t2 + t);
        w3 = 0.5f * (t3 - t2);
    }
}


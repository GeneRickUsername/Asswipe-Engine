namespace Asswipe.Shared.Animation;

/// <summary>
/// Shape of a pose-to-pose blend. Linear interpolation is available but never the default: a linear weight has a
/// velocity discontinuity at every key pose and reads as stiff, robotic snapping (see <c>Animation Bootcamp</c>).
/// </summary>
public enum PoseBlendCurve : byte
{
    /// <summary>Plain lerp/slerp. Constant velocity, visible kinks at every key.</summary>
    Linear,

    /// <summary>Cubic Hermite with zero end tangents (3t^2 - 2t^3): eases out of and into every key pose.</summary>
    SmoothStep,

    /// <summary>Quintic (6t^5 - 15t^4 + 10t^3): like SmoothStep but with zero acceleration at the keys too.</summary>
    SmootherStep,

    /// <summary>Cubic Hermite with explicit end slopes <see cref="PoseBlendSettings.TangentIn"/>/<see cref="PoseBlendSettings.TangentOut"/> (1, 1 = linear; 0, 0 = SmoothStep; &gt;1 = overshoot).</summary>
    Hermite,

    /// <summary>Half-cosine ease in/out.</summary>
    SineInOut,

    /// <summary>Cubic ease-in: slow start, fast arrival (anticipation into a contact).</summary>
    EaseIn,

    /// <summary>Cubic ease-out: fast start, gentle settle.</summary>
    EaseOut,

    /// <summary>Ease-out that overshoots by <see cref="PoseBlendSettings.Overshoot"/> and settles back (follow-through).</summary>
    BackOut,

    /// <summary>
    /// Sequences only: uniform Catmull-Rom spline through the previous, current, next and next-but-one
    /// poses, so the motion keeps a continuous velocity <em>through</em> each key instead of stopping on it. On a plain
    /// pair blend it falls back to SmoothStep.
    /// </summary>
    CatmullRom,

    /// <summary>
    /// Time-domain spring-damper (<see cref="PoseBlendSettings.Frequency"/>, <see cref="PoseBlendSettings.DampingRatio"/>).
    /// Used for transitions and speed-tier weights, where the target can change mid-blend; a damping ratio below 1
    /// overshoots. On a static 0..1 parameter (sequence phase) it falls back to SmoothStep.
    /// </summary>
    Spring
}

/// <summary>Blend curve plus its parameters. YAML: <c>{ curve: Hermite, tangentIn: 0.4, tangentOut: 1.6 }</c>.</summary>
public struct PoseBlendSettings
{
    public PoseBlendCurve Curve;

    /// <summary>Hermite slope at t = 0 (in units of the 0..1 span).</summary>
    public float TangentIn;

    /// <summary>Hermite slope at t = 1.</summary>
    public float TangentOut;

    /// <summary>BackOut overshoot amount (1.70158 is the classic ~10% overshoot).</summary>
    public float Overshoot;

    /// <summary>Spring natural frequency in Hz.</summary>
    public float Frequency;

    /// <summary>Spring damping ratio: 1 = critically damped (no overshoot), &lt; 1 bouncy, &gt; 1 sluggish.</summary>
    public float DampingRatio;

    public PoseBlendSettings()
    {
        Curve = PoseBlendCurve.SmoothStep;
        TangentIn = 0f;
        TangentOut = 0f;
        Overshoot = 1.70158f;
        Frequency = 3f;
        DampingRatio = 1f;
    }

    public PoseBlendSettings(PoseBlendCurve curve) : this() => Curve = curve;

    public readonly bool IsTimeDomain => Curve == PoseBlendCurve.Spring;

    /// <summary>Maps a raw 0..1 blend parameter to a blend weight. Results can leave 0..1 (Hermite / BackOut overshoot).</summary>
    public readonly float Evaluate(float t) => PoseEasing.Evaluate(this, t);
}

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

/// <summary>
/// Semi-implicit damped spring on a scalar (stable at any frame time used by the engine). Used for animation-side speed
/// estimates and blend weights, never for gameplay velocity: gameplay stays responsive, the animation catches up.
/// </summary>
public static class SpringDamper
{
    public static float Step(ref float value, ref float velocity, float target, float frequencyHz, float dampingRatio, float dt)
    {
        if (!float.IsFinite(value) || !float.IsFinite(velocity))
        {
            value = target;
            velocity = 0f;
            return value;
        }

        if (dt <= 0f) return value;
        if (frequencyHz <= 0f || !float.IsFinite(frequencyHz))
        {
            value = target;
            velocity = 0f;
            return value;
        }

        float omega = MathF.Tau * frequencyHz;
        float zeta = MathF.Max(0f, float.IsFinite(dampingRatio) ? dampingRatio : 1f);

        // Implicit Euler on x'' = w^2 (target - x) - 2 z w x' : unconditionally stable.
        float f = 1f + 2f * dt * zeta * omega;
        float oo = omega * omega;
        float hoo = dt * oo;
        float hhoo = dt * hoo;
        float detInv = 1f / (f + hhoo);
        float newValue = (f * value + dt * velocity + hhoo * target) * detInv;
        float newVelocity = (velocity + hoo * (target - value)) * detInv;

        value = newValue;
        velocity = newVelocity;
        return value;
    }
}

namespace Asswipe.Shared.Animation;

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


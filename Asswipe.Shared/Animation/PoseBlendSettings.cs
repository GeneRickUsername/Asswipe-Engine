namespace Asswipe.Shared.Animation;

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


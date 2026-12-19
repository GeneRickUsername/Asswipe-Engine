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


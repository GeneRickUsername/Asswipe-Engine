namespace Asswipe.Shared.Physics;

/// <summary>How a body thrown against a surface comes back off it: soft hits settle, hard ones bounce.</summary>
public static class SurfaceRebound
{
    /// <summary>Share of the speed into the surface that a hit at <see cref="HardSpeed"/> gives back.</summary>
    public const float Share = 0.3f;

    /// <summary>Hits up to this speed (m/s, into the surface) give nothing back...</summary>
    public const float SoftSpeed = 4f;

    /// <summary>...and from this speed on the bounce grows with the root of the speed only: a body gives way more the harder it lands.</summary>
    public const float HardSpeed = 8f;

    /// <summary>Speed (m/s) away from the surface after hitting it at <paramref name="into"/> (m/s along its normal).</summary>
    public static float Speed(float into)
    {
        if (into <= SoftSpeed) return 0f;
        if (into < HardSpeed) return into * Share * (into - SoftSpeed) / (HardSpeed - SoftSpeed);
        return Share * MathF.Sqrt(into * HardSpeed);
    }
}

using System.Numerics;

namespace Asswipe.Shared.Data.Cars;

/// <summary>The way the plates of a track go round: ahead along the top, down at the front, back along the ground, and up again.</summary>
/// <param name="Straight">Metres of it that are straight, at the top and again at the bottom.</param>
/// <param name="Radius">Of its two ends (m).</param>
public readonly record struct TrackLoop(float Straight, float Radius)
{
    public float Length => 2f * Straight + MathF.Tau * Radius;

    /// <summary>A place on it. X is ahead and Y is up, from its middle.</summary>
    /// <param name="along">Metres from where the top starts, at the back.</param>
    /// <param name="out_">The way out of the loop there.</param>
    public Vector2 At(float along, out Vector2 out_)
    {
        along -= MathF.Floor(along / Length) * Length;
        float half = Straight * 0.5f, bend = MathF.PI * Radius;
        // The bottom half is the top half turned round.
        bool under = along >= Straight + bend;
        if (under) along -= Straight + bend;
        Vector2 at;
        if (along < Straight) (at, out_) = (new Vector2(along - half, Radius), Vector2.UnitY);
        else
        {
            var (sin, cos) = MathF.SinCos((along - Straight) / Radius);
            out_ = new Vector2(sin, cos);
            at = new Vector2(half, 0f) + out_ * Radius;
        }
        if (!under) return at;
        out_ = -out_;
        return -at;
    }
}

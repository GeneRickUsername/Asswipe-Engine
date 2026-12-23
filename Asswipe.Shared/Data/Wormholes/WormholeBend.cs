namespace Asswipe.Shared.Data.Wormholes;

/// <summary>
/// How far a wormhole turns light around its middle in all (radians), on top of the straight line. A step toward the middle is
/// 1 / sqrt(1 - (radius / r)^fall) times as long as it looks (wormhole_view.frag works out the same along the way). In tables, so that a
/// ray only has to look it up.
/// </summary>
public static class WormholeBend
{
    /// <summary>Entries of a table. They lie closer together toward 1, where light runs around the mouth again and again.</summary>
    public const int Entries = 32;
    private const int Steps = 96;
    private const double Closest = 0.99999;

    /// <summary>What light is turned that passes at 1 / <paramref name="share"/> radii, from far away to far away.</summary>
    public static double Past(double share, double fall)
    {
        double part = Math.Clamp(share, 0.0, Closest);
        return 2.0 * Sum(at => Longer(Math.Sin(at) * part, fall));
    }

    /// <summary>What light is turned on both sides of the throat together, when it meets the mouth at <paramref name="off"/>: 0 straight at
    /// the middle, 1 at the rim.</summary>
    public static double Through(double off, double fall)
    {
        double past = Math.Clamp(off, 0.0, Closest);
        return 2.0 * Sum(at =>
        {
            double up = Math.Sin(at);
            return Longer(up, fall) * past * Math.Cos(at) / Math.Sqrt(Math.Max(1.0 - past * past * up * up, 1e-9));
        });
    }

    /// <summary>A table of one of the two, for <see cref="Read"/>.</summary>
    public static float[] Table(Func<double, double, double> of, double fall)
    {
        var table = new float[Entries];
        for (int i = 0; i < Entries; i++)
        {
            double left = 1.0 - (double)i / (Entries - 1);
            table[i] = (float)of(1.0 - left * left, fall);
        }
        return table;
    }

    /// <summary>As in mouths.glsl.</summary>
    public static float Read(ReadOnlySpan<float> table, float share)
    {
        float at = (1f - MathF.Sqrt(Math.Clamp(1f - share, 0f, 1f))) * (Entries - 1);
        int low = Math.Min((int)at, Entries - 2);
        return float.Lerp(table[low], table[low + 1], at - low);
    }

    private static double Longer(double inside, double fall) => 1.0 / Math.Sqrt(Math.Max(1.0 - Math.Pow(Math.Max(inside, 0.0), fall), 1e-9)) - 1.0;

    /// <summary>From far away (0) to where it is closest (a right angle), in steps that get shorter toward there.</summary>
    private static double Sum(Func<double, double> longer)
    {
        double sum = 0.0;
        for (int i = 0; i < Steps; i++)
        {
            double s = (i + 0.5) / Steps;
            sum += s * longer(Math.PI / 2.0 * (1.0 - s * s));
        }
        return sum * Math.PI / Steps;
    }
}

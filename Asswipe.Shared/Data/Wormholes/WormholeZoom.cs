namespace Asswipe.Shared.Data.Wormholes;

/// <summary>
/// How far the camera is from a player on their way through a wormhole. It only depends on how far they are from a mouth, so it looks the
/// same in and out and never jumps: from its usual distance it comes close, and at the mouth itself it is right at the player, since on
/// the other side there is no room behind them yet.
/// </summary>
public static class WormholeZoom
{
    /// <summary>The camera never moves faster than the player does while this many times its distance is left to draw in.</summary>
    private const double Slope = 1.5;

    /// <param name="usual">How far the camera would be otherwise.</param>
    /// <param name="away">How far the player is from the nearest mouth, on either side of it (m).</param>
    /// <param name="throat">They are between the two mouths: then it stays close.</param>
    /// <param name="close">How far it is when it is close.</param>
    /// <param name="near">How far from a mouth it starts to come closer.</param>
    /// <param name="least">What is left right at the mouth.</param>
    public static double Length(double usual, double away, bool throat, double close, double near, double least)
    {
        close = Math.Min(close, usual);
        least = Math.Min(least, close);
        away = Math.Max(away, 0.0);
        double length = least + (close - least) * Ease(away / (Slope * close));
        return throat ? length : length + (usual - close) * Ease((away - close) / Math.Max(near - close, Slope * (usual - close)));
    }

    private static double Ease(double share)
    {
        if (!(share > 0.0)) return 0.0;
        share = Math.Min(share, 1.0);
        return share * share * (3.0 - 2.0 * share);
    }
}

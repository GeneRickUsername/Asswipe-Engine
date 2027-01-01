using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>What a place to build has to be like.</summary>
/// <param name="Size">How wide (m) it is.</param>
/// <param name="Steepest">The steepest it may be (degrees).</param>
/// <param name="Coast">Water has to be this near (m). 0: it doesn't matter.</param>
public readonly record struct SiteWish(double Size, double Steepest, double Coast = 0.0);

/// <summary>Searches a whole planet for the flattest dry places.</summary>
public static class SiteFinder
{
    public readonly record struct Found(Vector3D<double> Way, GroundSite Site);

    /// <param name="points">How many places all over the planet are tried.</param>
    /// <param name="most">How many are wanted.</param>
    /// <param name="apart">How far (m) they are from each other.</param>
    public static List<Found> Find(PlanetGround ground, SiteWish wish, int points, int most, double apart)
    {
        double half = Math.Max(1.0, wish.Size * 0.5);
        var tried = new Found?[points];
        Parallel.For(0, points, i =>
        {
            // Evenly over the ball, along a spiral.
            double y = 1.0 - 2.0 * (i + 0.5) / points, across = Math.Sqrt(1.0 - y * y);
            var (sin, cos) = Math.SinCos(i * Math.PI * (3.0 - Math.Sqrt(5.0)));
            var way = new Vector3D<double>(cos * across, y, sin * across);
            if (GroundSite.Depth(ground, way, ground.At(way, half).Height) > 0.0 || wish.Coast > 0.0 && !Coastal(ground, way, wish.Coast)) return;
            tried[i] = new(way, GroundSite.Of(ground, way, half, half * 0.5));
        });
        var found = new List<Found>();
        double least = Math.Cos(Math.Min(Math.PI, apart / ground.Radius));
        foreach (var start in tried.OfType<Found>().Where(f => f.Site.Water <= 0.0).OrderBy(f => f.Site.Slope))
        {
            if (found.Count >= most) break;
            if (Near(start.Way)) continue;
            var best = Settle(ground, start with { Site = GroundSite.Of(ground, start.Way, half) }, wish, half);
            if (best.Site.Wrong(wish.Steepest) == null && !Near(best.Way)) found.Add(best);
        }
        return found.OrderBy(f => f.Site.Slope).ToList();

        bool Near(Vector3D<double> way) => found.Exists(f => Vector3D.Dot(f.Way, way) > least);
    }

    /// <summary>Goes on to flatter ground beside it, in ever smaller steps.</summary>
    private static Found Settle(PlanetGround ground, Found at, SiteWish wish, double half)
    {
        for (double step = half * 2.0; step > half * 0.2; step *= 0.5)
            for (int i = 0; i < 4; i++)
            {
                var way = GroundSite.Beside(at.Way, step / ground.Radius, i * Math.PI * 0.5);
                var site = GroundSite.Of(ground, way, half);
                if (site.Water <= 0.0 && (site.Slope < at.Site.Slope || at.Site.Water > 0.0) && (wish.Coast <= 0.0 || Coastal(ground, way, wish.Coast))) at = new(way, site);
            }
        return at;
    }

    public static bool Coastal(PlanetGround ground, Vector3D<double> way, double within)
    {
        for (int ring = 1; ring <= 2; ring++)
            for (int i = 0; i < 8; i++)
            {
                var beside = GroundSite.Beside(way, within * ring * 0.5 / ground.Radius, i * Math.PI * 0.25);
                if (GroundSite.Depth(ground, beside, ground.At(beside, within * 0.1).Height) > 0.0) return true;
            }
        return false;
    }
}

using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Gives the streets of a settlement heights that can be walked on any land: crossroads first, so that no street between two
/// of them is too steep, then each street between its crossroads, smoothed and with a limited grade. The ground is cut and
/// filled to these heights afterwards (<see cref="SettlementGrading"/>).
/// </summary>
public static class StreetProfile
{
    /// <summary>What a kind of road allows. A dirt road follows the land more closely and is steeper.</summary>
    private readonly record struct Rules(double MostGrade, double SmoothMeters);

    private static readonly Rules Paved = new(MostGrade: 0.20, SmoothMeters: 9.0);
    private static readonly Rules Dirt = new(MostGrade: 0.34, SmoothMeters: 3.5);

    /// <summary>Moves the crossroads and roads of <paramref name="plan"/> to walkable heights. What lies on a square takes the height of the square.</summary>
    public static void Apply(SettlementPlanner.Plan plan, bool pavedRoad, IReadOnlyList<TerrainGradePad> squares, PlanetGround ground, PlanetFrame frame)
    {
        var rules = pavedRoad ? Paved : Dirt;

        (Vector3D<double> Dir, double Height) Local(Vector3D<double> world)
        {
            var p = frame.In(world);
            double len = p.Length;
            return len > 1e-6 ? (p / len, len - ground.Radius) : (Vector3D<double>.UnitY, 0.0);
        }
        Vector3D<double> World(Vector3D<double> dir, double height) => frame.Out(dir * (ground.Radius + height));
        double? OnSquare(Vector3D<double> dir)
        {
            foreach (var sq in squares)
                if (sq.TryEvaluate(dir, ground.Radius, out double h, out double w) && w > 0.5) return h;
            return null;
        }

        var hubs = new (Vector3D<double> Dir, double Height, bool Fixed)[plan.Hubs.Count];
        for (int i = 0; i < hubs.Length; i++)
        {
            var (dir, height) = Local(plan.Hubs[i].Position);
            double? square = OnSquare(dir);
            hubs[i] = (dir, square ?? height, square != null);
        }
        int HubAt(Vector3D<double> end)
        {
            int best = -1;
            double least = 4.0;
            for (int i = 0; i < hubs.Length; i++)
            {
                double d = (plan.Hubs[i].Position - end).LengthSquared;
                if (d < least) (least, best) = (d, i);
            }
            return best;
        }

        var ends = plan.Roads.Select(r => r.Stations.Count < 2 ? (-1, -1) : (HubAt(r.Stations[0].Position), HubAt(r.Stations[^1].Position))).ToList();
        LimitHubs(plan, hubs, ends, rules.MostGrade * 0.9);

        for (int r = 0; r < plan.Roads.Count; r++)
        {
            var road = plan.Roads[r];
            if (road.Stations.Count < 2) continue;
            int count = road.Stations.Count;
            var at = new double[count];
            var heights = new double[count];
            var dirs = new Vector3D<double>[count];
            for (int i = 0; i < count; i++)
            {
                (dirs[i], heights[i]) = Local(road.Stations[i].Position);
                at[i] = road.Stations[i].DistanceMeters;
            }
            var (a, b) = ends[r];
            double start = a >= 0 ? hubs[a].Height : heights[0], end = b >= 0 ? hubs[b].Height : heights[^1];
            var made = Walkable(at, heights, start, end, road.StartHubRadius, road.EndHubRadius, rules.SmoothMeters, rules.MostGrade);
            for (int i = 0; i < count; i++)
                road.Stations[i] = road.Stations[i] with { Position = World(dirs[i], OnSquare(dirs[i]) ?? made[i]) };
        }
        for (int i = 0; i < hubs.Length; i++)
            plan.Hubs[i] = plan.Hubs[i] with { Position = World(hubs[i].Dir, hubs[i].Height) };
    }

    /// <summary>Brings crossroads closer in height until every road between two of them can keep to <paramref name="grade"/>.</summary>
    private static void LimitHubs(SettlementPlanner.Plan plan, (Vector3D<double> Dir, double Height, bool Fixed)[] hubs, List<(int A, int B)> ends, double grade)
    {
        for (int pass = 0; pass < 64; pass++)
        {
            bool moved = false;
            for (int r = 0; r < ends.Count; r++)
            {
                var (a, b) = ends[r];
                if (a < 0 || b < 0 || a == b || hubs[a].Fixed && hubs[b].Fixed) continue;
                var road = plan.Roads[r];
                double run = Math.Max(1.0, road.Stations[^1].DistanceMeters - road.StartHubRadius - road.EndHubRadius);
                double over = Math.Abs(hubs[b].Height - hubs[a].Height) - run * grade;
                if (over < 0.01) continue;
                double shift = Math.Sign(hubs[b].Height - hubs[a].Height) * over;
                double shareA = hubs[a].Fixed ? 0.0 : hubs[b].Fixed ? 1.0 : 0.5;
                hubs[a].Height += shift * shareA;
                hubs[b].Height -= shift * (1.0 - shareA);
                moved = true;
            }
            if (!moved) return;
        }
    }

    /// <summary>
    /// Heights at <paramref name="at"/> (m along the road) close to <paramref name="land"/>, level on the crossroads at both ends and never
    /// steeper than <paramref name="grade"/>, or than the straight way between the ends if that is steeper.
    /// </summary>
    public static double[] Walkable(double[] at, double[] land, double start, double end, double startFlat, double endFlat, double smooth, double grade)
    {
        int count = at.Length;
        if (count == 0) return [];
        smooth = Math.Max(1e-3, smooth);
        double from = Math.Min(startFlat, at[^1] * 0.4), to = Math.Max(at[^1] - endFlat, at[^1] * 0.6);
        grade = Math.Max(grade, Math.Abs(end - start) / Math.Max(1.0, to - from));

        var soft = new double[count];
        for (int i = 0; i < count; i++)
        {
            double sum = 0, weight = 0;
            for (int j = 0; j < count; j++)
            {
                double away = (at[j] - at[i]) / smooth, w = Math.Exp(-away * away * 2.0);
                sum += w * land[j];
                weight += w;
            }
            soft[i] = sum / weight;
        }

        var made = new double[count];
        for (int i = 0; i < count; i++)
        {
            // The middle between the highest and the lowest road of this grade around the land.
            double over = double.MaxValue, under = double.MinValue;
            for (int j = 0; j < count; j++)
            {
                double reach = grade * Math.Abs(at[j] - at[i]);
                over = Math.Min(over, soft[j] + reach);
                under = Math.Max(under, soft[j] - reach);
            }
            double sinceStart = Math.Max(0.0, at[i] - from), tillEnd = Math.Max(0.0, to - at[i]);
            double low = Math.Max(start - grade * sinceStart, end - grade * tillEnd), high = Math.Min(start + grade * sinceStart, end + grade * tillEnd);
            made[i] = Math.Clamp((over + under) * 0.5, Math.Min(low, high), Math.Max(low, high));
        }
        return made;
    }
}

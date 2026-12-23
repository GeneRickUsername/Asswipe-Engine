using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>
/// Power from heat. Heat crosses between generator plates that touch, from the hotter net to the colder one, and part of it
/// becomes electricity while something asks for it. The rest ends up in the colder net, so nothing is lost or made up.
/// </summary>
public static class HeatPower
{
    /// <summary>Two plates that touch, with a net each.</summary>
    internal readonly record struct Pair(PipePart A, PipePart B);

    /// <summary>The share of the heat crossing that can become electricity.</summary>
    /// <param name="efficiency">What the plate reaches of what physics allows (0..1).</param>
    public static double Share(double hot, double cold, double efficiency) =>
        hot > cold && Warmth.Kelvin(hot) > 0.0 ? efficiency * (1.0 - Warmth.Kelvin(cold) / Warmth.Kelvin(hot)) : 0.0;

    /// <summary>Passes the heat of some seconds, and returns the kW that could have been made. No more than <paramref name="wanted"/> (kW) is.</summary>
    public static double Step(PipeMap pipes, double wanted, double seconds)
    {
        double could = 0.0, left = Math.Max(0.0, wanted) * seconds;
        foreach (var (a, b) in pipes.Plates)
        {
            if (pipes.Worked(a) is not { } hot || pipes.Worked(b) is not { } cold || hot == cold || pipes.Kind(a) is not { } one || pipes.Kind(b) is not { } other) continue;
            if (hot.Temperature < cold.Temperature) (hot, cold) = (cold, hot);
            double share = Share(hot.Temperature, cold.Temperature, Math.Min(one.Efficiency, other.Efficiency));
            double crossed = Warmth.Passed(Math.Min(one.Passes, other.Passes), hot.Temperature, hot.HeatCapacity, cold.Temperature, cold.HeatCapacity, seconds);
            double made = Math.Min(crossed * share, left);
            could += crossed * share;
            left -= made;
            hot.Warm(-crossed);
            cold.Warm(crossed - made);
        }
        return seconds > 0.0 ? could / seconds : 0.0;
    }

    /// <summary>The plates that touch one of these: beside it but not joined to it, or in the same cell for another state.</summary>
    internal static IEnumerable<Pair> Touching(PipeGrid grid, IEnumerable<PipePart> plates, Func<PipePart, bool> isPlate)
    {
        foreach (var plate in plates)
            foreach (var carries in Enum.GetValues<SubstanceState>())
            {
                if (carries > plate.Carries && grid.At(plate.Cell, carries) is { } with && isPlate(with)) yield return new(plate, with);
                // Half of the sides, so that no pair is found twice.
                for (int s = 0; s < BlockSides.Count; s++)
                    if ((BlockSide)s is var side && side < side.Opposite() && grid.At(plate.Cell.Next(side), carries) is { } beside && isPlate(beside) && grid.Joined(plate, side) != beside)
                        yield return new(plate, beside);
            }
    }
}

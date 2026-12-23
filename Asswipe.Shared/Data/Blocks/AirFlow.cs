using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>Moves gas through the openings between zones. Nothing is made or lost, except to and from outside. The gas takes its heat along.</summary>
public static class AirFlow
{
    /// <param name="outside">Litres of each gas in 1 m^3 outside. It never changes, whatever flows in or out.</param>
    /// <param name="backwards">Go through the openings in reverse. Turning it every step keeps gas from favouring one direction.</param>
    public static void Step(AirMap map, RoomAirPrototype settings, GasMix outside, double seconds, bool backwards = false)
    {
        if (map.Openings.Count == 0 || seconds <= 0.0) return;
        for (int i = 0; i < map.Openings.Count; i++)
        {
            var opening = map.Openings[backwards ? map.Openings.Count - 1 - i : i];
            var a = map.Find(opening.A)!;
            var b = map.Find(opening.B);
            if (opening.EqualAt == (a.Gas.Version, b?.Gas.Version ?? 0)) continue;
            bool differed = Exchange(a.Gas, a.Room, b?.Gas, b?.Room ?? 0.0, outside, opening.Area, seconds, settings.MaxStepShare, settings, out double blown);
            opening.Flow = blown / seconds;
            if (!differed) opening.EqualAt = (a.Gas.Version, b?.Gas.Version ?? 0);
        }

        foreach (var zone in map.Zones.Where(z => z.Holed && Differ(z.Gas, z.Room, null, 0.0, outside) <= settings.SameAsOutside * GasMix.LitresPerCubicMetre).ToList()) map.Dissolve(zone);
    }

    /// <summary>
    /// Moves gas through one opening between two spaces for some seconds. False when they are as good as equal and were left alone.
    /// </summary>
    /// <param name="b">The other space; null is outside.</param>
    /// <param name="volumeA">m^3, as <paramref name="volumeB"/>.</param>
    /// <param name="outside">Litres of each gas in 1 m^3 outside. It never changes.</param>
    /// <param name="area">m^2 of the opening.</param>
    /// <param name="share">Most of the way to equal this may go. Below 1 when many openings of one space are stepped together.</param>
    public static bool Exchange(GasMix a, double volumeA, GasMix? b, double volumeB, GasMix outside, double area, double seconds, double share, RoomAirPrototype settings) =>
        Exchange(a, volumeA, b, volumeB, outside, area, seconds, share, settings, out _);

    /// <summary>The same, and how many m^3 (at the high side's pressure) blew from a to b. Below 0 the other way.</summary>
    public static bool Exchange(GasMix a, double volumeA, GasMix? b, double volumeB, GasMix outside, double area, double seconds, double share, RoomAirPrototype settings, out double blown)
    {
        blown = 0.0;
        if (Differ(a, volumeA, b, volumeB, outside) <= settings.Equal * GasMix.LitresPerCubicMetre) return false;

        double outsideLitres = outside.Fills;
        double pa = a.Fills / volumeA, pb = b != null ? b.Fills / volumeB : outsideLitres;
        double high = Math.Max(pa, pb), low = Math.Min(pa, pb);
        // The m^3 that would make the two sides equal at once.
        double equalizing = (b != null ? volumeA * volumeB / (volumeA + volumeB) : volumeA) * share;

        // From high pressure to low.
        double moved = Math.Min((high - low) * equalizing, high * Rate(low / high, settings) * area * seconds);
        if (moved > 0.0)
        {
            blown = (pa > pb ? moved : -moved) / high;
            var taken = Take(pa > pb ? a : b, moved);
            if (pa > pb) b?.Add(taken);
            else a.Add(taken);
        }

        // And a slow swap of equal amounts, so gases mix without a draught.
        double swapped = low * Math.Min(settings.MixSpeed * area * seconds, equalizing);
        if (swapped <= 0.0) return true;
        GasMix fromA = Take(a, swapped), fromB = Take(b, swapped);
        a.Add(fromB);
        b?.Add(fromA);
        return true;

        GasMix Take(GasMix? mix, double litres)
        {
            if (mix != null) return mix.Take(mix.Fills is > 0.0 and var all ? litres / all : 0.0);
            var taken = a.Take(0.0);
            if (outsideLitres > 0.0) taken.Add(outside, litres / outsideLitres);
            return taken;
        }
    }

    /// <summary>The biggest difference in any gas or in how much they press, in litres per m^3.</summary>
    private static double Differ(GasMix a, double volumeA, GasMix? b, double volumeB, GasMix outside)
    {
        double InB(string gas) => b != null ? b[gas] / volumeB : outside[gas];
        double biggest = Math.Abs(a.Fills / volumeA - (b != null ? b.Fills / volumeB : outside.Fills));
        foreach (var (gas, litres) in a.Litres) biggest = Math.Max(biggest, Math.Abs(litres / volumeA - InB(gas)));
        foreach (string gas in (b ?? outside).Litres.Keys) biggest = Math.Max(biggest, Math.Abs(a[gas] / volumeA - InB(gas)));
        return biggest;
    }

    /// <summary>
    /// m^3 a second (at the high side's pressure) through 1 m^2: full speed into a much lower pressure, slowing to nothing as
    /// the two get equal (the flow through an orifice).
    /// </summary>
    public static double Rate(double ratio, RoomAirPrototype settings)
    {
        double k = settings.HeatRatio;
        double critical = Math.Pow(2.0 / (k + 1.0), k / (k - 1.0));
        double full = settings.VacuumSpeed * settings.FlowScale;
        if (ratio <= critical) return full;
        double Shape(double r) => Math.Pow(r, 2.0 / k) - Math.Pow(r, (k + 1.0) / k);
        return full * Math.Sqrt(Math.Max(0.0, Shape(ratio) / Shape(critical)));
    }
}

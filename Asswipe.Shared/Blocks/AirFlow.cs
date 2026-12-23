using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Blocks;

/// <summary>Moves gas through the openings between zones. Nothing is made or lost, except to and from outside.</summary>
public static class AirFlow
{
    /// <param name="outside">Litres of each gas in 1 m^3 outside. It never changes, whatever flows in or out.</param>
    /// <param name="backwards">Go through the openings in reverse. Turning it every step keeps gas from favouring one direction.</param>
    public static void Step(AirMap map, RoomAirPrototype settings, GasMix outside, double seconds, bool backwards = false)
    {
        if (map.Openings.Count == 0 || seconds <= 0.0) return;
        double outsideLitres = outside.Total;

        for (int i = 0; i < map.Openings.Count; i++)
        {
            var opening = map.Openings[backwards ? map.Openings.Count - 1 - i : i];
            var a = map.Find(opening.A)!;
            var b = map.Find(opening.B);
            if (opening.EqualAt == (a.Gas.Version, b?.Gas.Version ?? 0)) continue;
            if (Differ(a, b) <= settings.Equal * GasMix.LitresPerCubicMetre)
            {
                opening.EqualAt = (a.Gas.Version, b?.Gas.Version ?? 0);
                continue;
            }

            double pa = a.Gas.Total / a.Volume, pb = b != null ? b.Gas.Total / b.Volume : outsideLitres;
            double high = Math.Max(pa, pb), low = Math.Min(pa, pb);
            // The m^3 that would make the two sides equal at once. A step only goes part of the way, as each zone has several neighbours.
            double equalizing = (b != null ? (double)a.Volume * b.Volume / (a.Volume + b.Volume) : a.Volume) * settings.MaxStepShare;

            // From high pressure to low.
            double moved = Math.Min((high - low) * equalizing, high * Rate(low / high, settings) * opening.Area * seconds);
            if (moved > 0.0)
            {
                var taken = Take(pa > pb ? a : b, moved);
                if (pa > pb) b?.Gas.Add(taken);
                else a.Gas.Add(taken);
            }

            // And a slow swap of equal amounts, so gases mix without a draught.
            double swapped = low * Math.Min(settings.MixSpeed * opening.Area * seconds, equalizing);
            if (swapped <= 0.0) continue;
            GasMix fromA = Take(a, swapped), fromB = Take(b, swapped);
            a.Gas.Add(fromB);
            b?.Gas.Add(fromA);
        }

        foreach (var zone in map.Zones.Where(z => z.Holed && Differ(z, null) <= settings.SameAsOutside * GasMix.LitresPerCubicMetre).ToList()) map.Dissolve(zone);

        GasMix Take(AirZone? zone, double litres)
        {
            if (zone != null) return zone.Gas.Total > 0.0 ? zone.Gas.Take(litres / zone.Gas.Total) : new GasMix();
            var taken = new GasMix();
            if (outsideLitres > 0.0) taken.Add(outside, litres / outsideLitres);
            return taken;
        }

        // The biggest difference in any gas, in litres per m^3.
        double Differ(AirZone a, AirZone? b)
        {
            double biggest = 0.0;
            foreach (var (gas, litres) in a.Gas.Litres) biggest = Math.Max(biggest, Math.Abs(litres / a.Volume - In(b, gas)));
            foreach (string gas in (b?.Gas ?? outside).Litres.Keys) biggest = Math.Max(biggest, Math.Abs(In(a, gas) - In(b, gas)));
            return biggest;
        }

        double In(AirZone? zone, string gas) => zone != null ? zone.Gas[gas] / zone.Volume : outside[gas];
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

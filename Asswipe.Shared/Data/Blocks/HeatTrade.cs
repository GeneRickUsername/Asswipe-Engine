using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Data.Substances;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>Heat between a surface and what is around it: the air of a zone, the air outside, or empty space.</summary>
public static class HeatTrade
{
    /// <summary>W that 1 m^2 of a perfect radiator gives off for each kelvin^4 (Stefan-Boltzmann).</summary>
    private const double Radiation = 5.670374e-8;

    /// <summary>kJ the thing behind a surface loses in some seconds; below 0 when it gets warmer. A zone gets as much.</summary>
    /// <param name="capacity">kJ that warm the thing by 1 degree.</param>
    /// <param name="area">m^2.</param>
    /// <param name="zone">The zone it is in; null is outside.</param>
    public static double Lost(double temperature, double capacity, double area, AirZone? zone, in Surroundings outside, RoomAirPrototype settings, double seconds)
    {
        var air = zone?.Gas ?? outside.Air;
        if (zone != null || air.Total > 0.0)
        {
            if (Math.Abs(temperature - air.Temperature) <= settings.EquallyWarm) return 0.0;
            double thick = Math.Min(1.0, air.Total / ((zone?.Room ?? 1.0) * GasMix.LitresPerCubicMetre));
            double lost = Warmth.Passed(settings.AirHeat / 1000.0 * thick * area, temperature, capacity,
                air.Temperature, zone != null ? air.HeatCapacity : double.PositiveInfinity, seconds);
            zone?.Gas.Warm(lost);
            return lost;
        }

        double apart = temperature - outside.SpaceTemperature;
        if (Math.Abs(apart) <= settings.EquallyWarm) return 0.0;
        double given = settings.Emissivity * Radiation / 1000.0 * area
            * (Math.Pow(Warmth.Kelvin(temperature), 4.0) - Math.Pow(Warmth.Kelvin(outside.SpaceTemperature), 4.0));
        return Warmth.Passed(given / apart, temperature, capacity, outside.SpaceTemperature, double.PositiveInfinity, seconds);
    }
}

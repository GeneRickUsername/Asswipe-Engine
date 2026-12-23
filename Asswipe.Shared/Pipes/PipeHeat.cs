using Asswipe.Shared.Blocks;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Pipes;
using Asswipe.Shared.Substances;

namespace Asswipe.Shared.Pipes;

/// <summary>
/// Passes heat between nets and what is around them, at its real speed: the air of a room, the air outside, or empty space.
/// One side always gets what the other loses. A pipe inside a solid block passes none until blocks hold heat.
/// </summary>
public static class PipeHeat
{
    /// <summary>W that 1 m^2 of a perfect radiator gives off for each kelvin^4 (Stefan-Boltzmann).</summary>
    private const double Radiation = 5.670374e-8;

    /// <param name="outside">Litres of each gas in 1 m^3 outside. Its temperature never changes.</param>
    public static void Step(PipeMap pipes, BlockGrid blocks, BlockCatalog catalog, AirMap air, RoomAirPrototype settings, GasMix outside, double seconds)
    {
        foreach (var surface in pipes.Surfaces(blocks, catalog, air))
        {
            var net = surface.Net;
            double here = net.HeatCapacity;
            var zone = air.Find(surface.Zone);
            var around = zone?.Gas ?? outside;
            double lost;
            if (zone != null || around.Total > 0.0)
            {
                if (Math.Abs(net.Temperature - around.Temperature) <= settings.EquallyWarm) continue;
                double thick = Math.Min(1.0, around.Total / ((zone?.Volume ?? 1.0) * GasMix.LitresPerCubicMetre));
                lost = Warmth.Passed(settings.AirHeat / 1000.0 * thick * surface.Area, net.Temperature, here,
                    around.Temperature, zone != null ? around.HeatCapacity : double.PositiveInfinity, seconds);
                zone?.Gas.Warm(lost);
            }
            else
            {
                double apart = net.Temperature - settings.SpaceTemperature;
                if (Math.Abs(apart) <= settings.EquallyWarm) continue;
                double given = settings.Emissivity * Radiation / 1000.0 * surface.Area
                    * (Math.Pow(Warmth.Kelvin(net.Temperature), 4.0) - Math.Pow(Warmth.Kelvin(settings.SpaceTemperature), 4.0));
                lost = Warmth.Passed(given / apart, net.Temperature, here, settings.SpaceTemperature, double.PositiveInfinity, seconds);
            }
            net.Warm(-lost);
        }

        foreach (var device in pipes.Devices)
            if (device.On && pipes.Kind(device) is { Heat: > 0f } kind && pipes.Worked(device) is { } net)
                net.Warm(Math.Clamp((kind.HeatTo - net.Temperature) * net.HeatCapacity, 0.0, kind.Heat * seconds));

        foreach (var net in pipes.Nets) net.Settle(settings.StandardPressure);
    }
}

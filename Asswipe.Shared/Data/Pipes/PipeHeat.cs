using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>
/// Passes heat between nets and what is around them, at its real speed: the air of a room, the air outside, empty space,
/// or the solid block it runs through. One side always gets what the other loses.
/// </summary>
public static class PipeHeat
{
    public static void Step(PipeMap pipes, BlockGrid blocks, BlockCatalog catalog, AirMap air, PatchMap? patches,
        RoomAirPrototype settings, BlockRulesPrototype rules, in Surroundings outside, double seconds)
    {
        foreach (var surface in pipes.Surfaces(blocks, catalog, air, patches))
        {
            var net = surface.Net;
            double lost;
            if (surface.Inside is { } block)
            {
                lost = Warmth.Passed(rules.PipeHeat / 1000.0 * surface.Area, net.Temperature, net.HeatCapacity, block.Temperature, block.HeatCapacity, seconds);
                block.Warm(lost);
            }
            else lost = HeatTrade.Lost(net.Temperature, net.HeatCapacity, surface.Area, air.Find(surface.Zone), outside, settings, seconds);
            net.Warm(-lost);
        }

        foreach (var device in pipes.Devices)
            if (device.On && pipes.Kind(device) is { Heat: > 0f } kind && pipes.Worked(device) is { } net)
                net.Warm(Math.Clamp((kind.HeatTo - net.Temperature) * net.HeatCapacity, 0.0, kind.Heat * seconds));

        foreach (var net in pipes.Nets) net.Settle(settings.StandardPressure);
    }
}

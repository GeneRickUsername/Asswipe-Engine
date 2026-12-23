using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>Bursts pipes that hold too much pressure, by the rules blocks follow. The weakest part of a net gives way.</summary>
public static class PipeStress
{
    public static void Step(PipeMap pipes, AirMap air, RoomAirPrototype settings, BlockRulesPrototype rules, in Surroundings outside, double seconds, Action<PipePart> burst)
    {
        foreach (var net in pipes.Nets.ToArray())
        {
            if (pipes.Weakest(net) is not var (part, holds) || holds <= 0.0) continue;
            double inside = net.Pressure(settings.StandardPressure);
            // Where it is open, the pressure has a way out.
            if (inside <= holds * net.Integrity || pipes.Openings.Any(o => (!o.Switched || o.Part.On) && pipes.NetOf(o.Part) == net)) continue;
            double around = air.ZoneAt(part.Cell)?.Pressure(settings.StandardPressure) ?? outside.Air.Fills / GasMix.LitresPerCubicMetre * settings.StandardPressure;
            net.Integrity = BlockStress.After(net.Integrity, inside - around, holds, seconds, rules);
            if (net.Integrity <= 0.0) burst(part);
        }
    }
}

using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>Moves things between nets and out of them: devices, vents and broken ends. Inside a net nothing has to move, it only changes state.</summary>
public static class PipeFlow
{
    /// <summary>Less room than this (litres) holds no gas worth moving.</summary>
    private const double Brim = 0.001;

    /// <param name="outside">Litres of each gas in 1 m^3 outside.</param>
    /// <param name="spill">Gets the liquid and solid that runs out of broken ends.</param>
    public static void Step(PipeMap pipes, BlockGrid blocks, BlockCatalog catalog, AirMap air, RoomAirPrototype settings, GasMix outside,
        double seconds, Action<BlockCell, GasMix> spill)
    {
        foreach (var device in pipes.Devices)
        {
            if (pipes.Kind(device) is not { } kind || !device.On && kind.Device != PipeDevice.Through || pipes.NetOf(device) is not { } behind || pipes.Ahead(device) is not { } ahead || behind == ahead) continue;
            // Ice and sludge get stuck in it. Powder is what a powder device is made for.
            double solid = behind.Carries == SubstanceState.Powder ? 0.0 : Math.Max(behind.SolidShare, ahead.SolidShare);
            double pace = seconds * Math.Max(0.0, 1.0 - solid / Math.Max(0.01, kind.BlockedAt));
            if (pace <= 0.0) continue;
            if (kind.Device == PipeDevice.Pump) Pump(kind, behind, ahead, pace, settings);
            else Even(kind, behind, ahead, outside, pace, settings);
        }

        foreach (var opening in pipes.Openings)
        {
            var part = opening.Part;
            if (opening.Switched && !part.On || pipes.Kind(part) is not { } kind || pipes.NetOf(part) is not { } net) continue;
            if (OpensInto(blocks, catalog, part.Cell, opening.Side) is not { } cell) continue;

            if (!opening.Vent) Leak(net, kind.LeakRate * seconds, litres => spill(cell, litres));

            var zone = air.ZoneAt(cell);
            if (net.Free <= Brim || opening.EqualAt == (net.Gas.Version, zone?.Gas.Version ?? 0)) continue;
            double area = opening.Vent ? kind.VentArea : kind.LeakArea;
            if (!AirFlow.Exchange(net.Gas, net.Free / GasMix.LitresPerCubicMetre, zone?.Gas, zone?.Room ?? 0.0, outside, area, seconds, 1.0, settings))
                opening.EqualAt = (net.Gas.Version, zone?.Gas.Version ?? 0);
            else net.EvenOut();
        }

        foreach (var net in pipes.Nets) net.Settle(settings.StandardPressure);
    }

    /// <summary>Liquid runs out of a broken end, and powder out of a powder pipe. Ice stays stuck.</summary>
    private static void Leak(PipeNet net, double litres, Action<GasMix> spill)
    {
        var runs = net.In(SubstanceState.Liquid);
        if (net.Carries == SubstanceState.Powder) runs.AddRange(net.In(SubstanceState.Powder));
        double there = runs.Sum(id => net[id]);
        if (there <= 0.0) return;
        double share = Math.Min(1.0, litres / there);
        var leaked = net.Rest.Take(0.0);
        foreach (string id in runs) leaked.Add(net.Rest.Take(id, net[id] * share));
        spill(leaked);
    }

    /// <summary>Where something in a cell opens: that cell, or past the solid block it runs through. Null: into more solid.</summary>
    internal static BlockCell? OpensInto(BlockGrid blocks, BlockCatalog catalog, BlockCell cell, BlockSide side)
    {
        if (catalog.HoldsAir(blocks, cell)) return cell;
        var next = cell.Next(side);
        return catalog.HoldsAir(blocks, next) ? next : null;
    }

    /// <summary>Carries what the pump is made for, or what a filter picks, as far as the net ahead can take it.</summary>
    private static void Pump(PipePartPrototype kind, PipeNet from, PipeNet to, double seconds, RoomAirPrototype settings)
    {
        var takes = kind.Only.Count > 0 ? kind.Only : from.In(from.Carries);
        double there = takes.Sum(id => from[id]);
        // A pump for liquid loses its grip on vapor.
        double grip = from.Carries == SubstanceState.Liquid ? 1.0 - from.VaporShare : 1.0;
        double room = to.Room(from.Carries, kind.MostPressure, settings.StandardPressure);
        if (from.Carries == SubstanceState.Gas) room *= Warmth.Kelvin(Warmth.Normal) / Warmth.Kelvin(from.Temperature);
        double moved = Math.Min(Math.Min(kind.Rate * grip * seconds, there), room);
        if (moved <= 0.0) return;
        double share = moved / there;
        foreach (string id in takes) from.Give(to, id, from[id] * share);
    }

    /// <summary>An open valve, or something it always passes through: the higher pressure pushes across until both are equal.</summary>
    private static void Even(PipePartPrototype kind, PipeNet a, PipeNet b, GasMix outside, double seconds, RoomAirPrototype settings)
    {
        double standard = settings.StandardPressure;
        var (high, low) = a.Pressure(standard) >= b.Pressure(standard) ? (a, b) : (b, a);
        double liquid = high.Carries == SubstanceState.Gas ? 0.0 : high.Litres(high.Carries);
        if (liquid <= 0.0)
        {
            if (a.Free <= Brim || b.Free <= Brim || !AirFlow.Exchange(a.Gas, a.Free / GasMix.LitresPerCubicMetre,
                    b.Gas, b.Free / GasMix.LitresPerCubicMetre, outside, kind.Area, seconds, 1.0, settings)) return;
            a.EvenOut();
            b.EvenOut();
            return;
        }

        // The litres that make the pressures meet: halve the range until it is found.
        double least = 0.0, most = Math.Min(Math.Min(liquid, kind.Rate * seconds), low.Free);
        if (high.PressureAfter(-most, standard) >= low.PressureAfter(most, standard)) least = most;
        else
            for (int i = 0; i < 40; i++)
            {
                double middle = (least + most) / 2.0;
                if (high.PressureAfter(-middle, standard) > low.PressureAfter(middle, standard)) least = middle;
                else most = middle;
            }
        // Two nets without any gas in them have nothing that pushes.
        if (least <= 1e-9 || high.Pressure(standard) <= 0.0) return;
        double share = least / liquid;
        foreach (string id in high.In(high.Carries)) high.Give(low, id, high[id] * share);
    }
}

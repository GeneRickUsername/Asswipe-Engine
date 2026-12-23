using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Puddles turning into gas in the air of their zone, and damp air turning back into liquid on the coldest surface. No mass is made or lost.</summary>
public static class Drying
{
    /// <summary>m^2 that even the last drop covers, so a puddle does come to an end.</summary>
    private const double SmallestArea = 0.1;

    /// <summary>One step for every patch of a map.</summary>
    public static void Step(SpillMap map, SubstanceCatalog substances, Func<string, FluidPrototype?> kinds, double standardPressure, double seconds)
    {
        foreach (var patch in map.Patches.ToList())
        {
            var zone = map.Ground.ZoneAt(patch.Cell);
            FollowSurface(map, patch, seconds);
            Dry(map, patch, zone, substances, kinds, standardPressure, seconds);
            Freeze(patch, substances, standardPressure);
            if (patch.Holds.Total <= SpillMap.Least) map.Touch(patch);
        }
    }

    /// <summary>It takes on the temperature of what it lies on, which gets the difference.</summary>
    private static void FollowSurface(SpillMap map, SpillPatch patch, double seconds)
    {
        if (map.Ground.Temperature(patch.Cell, patch.Against) is not { } surface) return;
        double heat = (surface - patch.Holds.Temperature) * patch.Holds.HeatCapacity * (1.0 - Math.Exp(-seconds / Math.Max(0.1, map.Rules.WarmSeconds)));
        patch.Holds.Warm(heat);
        map.Ground.Warm(patch.Cell, patch.Against, -heat);
    }

    private static void Dry(SpillMap map, SpillPatch patch, AirZone? zone, SubstanceCatalog substances, Func<string, FluidPrototype?> kinds, double standardPressure, double seconds)
    {
        double liquid = map.Liquid(patch), film = map.Film(patch);
        if (liquid <= 0.0 || film <= 0.0) return;
        double area = Math.Clamp(liquid / film, SmallestArea, 1.0), pressure = zone?.Pressure(standardPressure) ?? map.Ground.OutsidePressure;
        double speed = map.Rules.DrySpeed * area * standardPressure / Math.Max(pressure, map.Rules.LeastPressure) * seconds;
        foreach (var (id, litres) in patch.Holds.Litres.Where(l => map.IsLiquid(l.Key)).ToList())
        {
            var dries = kinds(id)?.Dries;
            if (substances.StatesOf(dries?.Into ?? id) is not { Vapor: { } vapor } states) continue;
            double most = states.MostVapor(patch.Holds.Temperature, standardPressure), room = zone?.Room * SpillMap.LitresPerCell ?? 0.0;
            double have = zone != null ? zone.Gas[vapor.Id] * vapor.KgPerLitre / room : pressure > 0.0 ? most * map.Rules.OutdoorDamp : 0.0;
            if (most <= have) continue;

            // Part of what goes stays as a crust.
            double leaves = dries is { Leaves.Length: > 0 } ? Math.Clamp(dries.LeavesShare, 0f, 0.99f) : 0.0;
            double kg = speed * (most - have) * litres / liquid;
            if (zone != null) kg = Math.Min(kg, (most - have) * room);
            double perLitre = substances[id].KgPerLitre, used = Math.Min(litres, kg / (1.0 - leaves) / perLitre);
            if (litres - used < SpillMap.Least) used = litres;
            kg = used * perLitre * (1.0 - leaves);

            patch.Holds.Add(id, -used);
            if (leaves > 0.0) patch.Holds.Add(dries!.Leaves, used * perLitre * leaves / substances[dries.Leaves].KgPerLitre);
            if (zone != null)
            {
                var gas = new GasMix(substances, patch.Holds.Temperature);
                gas.Add(vapor.Id, kg / vapor.KgPerLitre);
                zone.Gas.Add(gas);
            }
            map.Ground.Warm(patch.Cell, patch.Against, -kg * vapor.StoredPerKg);
        }
    }

    private static void Freeze(SpillPatch patch, SubstanceCatalog substances, double standardPressure)
    {
        foreach (string id in patch.Holds.Litres.Keys)
        {
            if (substances.StatesOf(id) is not { Solid: { } solid } states || states.Vapor?.Id == id) continue;
            bool frozen = solid.Id == id;
            if (frozen ? patch.Holds.Temperature < states.FreezesAt : patch.Holds.Temperature >= states.FreezesAt) continue;
            StateChanges.Settle(new GasMix(substances, patch.Holds.Temperature), patch.Holds, 0.0, substances, standardPressure);
            return;
        }
    }

    public static bool TooDamp(AirZone zone, SubstanceCatalog substances, double standardPressure)
    {
        foreach (string id in zone.Gas.Litres.Keys)
            if (Over(zone, id, substances, standardPressure) > SpillMap.Least) return true;
        return false;
    }

    /// <summary>kg of a vapor over what the air can hold.</summary>
    private static double Over(AirZone zone, string id, SubstanceCatalog substances, double standardPressure) =>
        substances.StatesOf(id) is { Vapor: { } vapor } states && vapor.Id == id
            ? zone.Gas[id] * vapor.KgPerLitre - states.MostVapor(zone.Gas.Temperature, standardPressure) * zone.Room * SpillMap.LitresPerCell : 0.0;

    /// <summary>Vapor that a zone's air can't hold gathers on its coldest surface.</summary>
    public static void Condense(SpillMap map, AirZone zone, SubstanceCatalog substances, double standardPressure)
    {
        foreach (string id in zone.Gas.Litres.Keys.ToList())
        {
            double over = Over(zone, id, substances, standardPressure);
            if (over <= SpillMap.Least || substances.StatesOf(id) is not { Vapor: { } vapor } states) continue;
            if (Coldest(map, zone) is not { } where) return;
            var liquid = new GasMix(substances, zone.Gas.Temperature);
            liquid.Add(states.Liquid.Id, -zone.Gas.Add(id, -over / vapor.KgPerLitre) * vapor.KgPerLitre / states.Liquid.KgPerLitre);
            var normal = -where.Side.Normal();
            map.Add(where.Cell, new System.Numerics.Vector3(0.5f) - normal * 0.5f, normal, liquid);
            map.Ground.Warm(where.Cell, where.Side, over * vapor.StoredPerKg);
        }
    }

    private static (BlockCell Cell, BlockSide Side)? Coldest(SpillMap map, AirZone zone)
    {
        (BlockCell, BlockSide)? found = null;
        double least = double.MaxValue;
        foreach (var cell in zone.Cells)
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                if (map.Ground.Open(cell, side)) continue;
                double temperature = map.Ground.Temperature(cell, side) ?? zone.Gas.Temperature;
                if (temperature >= least) continue;
                least = temperature;
                found = (cell, side);
            }
        return found;
    }
}

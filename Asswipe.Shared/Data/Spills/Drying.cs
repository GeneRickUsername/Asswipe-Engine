using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Puddles evaporating into ambient air and freezing/melting according to temperature.</summary>
public static class Drying
{
    private const double SmallestArea = 0.1;

    public static void Step(SpillMap map, SubstanceCatalog substances, Func<string, FluidPrototype?> kinds, double standardPressure, double seconds)
    {
        foreach (var patch in map.Patches.ToList())
        {
            FollowSurface(map, patch, seconds);
            Dry(map, patch, substances, kinds, standardPressure, seconds);
            Freeze(patch, substances, standardPressure);
            if (patch.Holds.Total <= SpillMap.Least) map.Touch(patch);
        }
    }

    private static void FollowSurface(SpillMap map, SpillPatch patch, double seconds)
    {
        if (map.Ground.Temperature(patch.Cell, patch.Against) is not { } surface) return;
        double heat = (surface - patch.Holds.Temperature) * patch.Holds.HeatCapacity * (1.0 - Math.Exp(-seconds / Math.Max(0.1, map.Rules.WarmSeconds)));
        patch.Holds.Warm(heat);
        map.Ground.Warm(patch.Cell, patch.Against, -heat);
    }

    private static void Dry(SpillMap map, SpillPatch patch, SubstanceCatalog substances, Func<string, FluidPrototype?> kinds, double standardPressure, double seconds)
    {
        double liquid = map.Liquid(patch), film = map.Film(patch);
        if (liquid <= 0.0 || film <= 0.0) return;
        double area = Math.Clamp(liquid / film, SmallestArea, 1.0), pressure = map.Ground.OutsidePressure;
        double speed = map.Rules.DrySpeed * area * standardPressure / Math.Max(pressure, map.Rules.LeastPressure) * seconds;
        foreach (var (id, litres) in patch.Holds.Litres.Where(l => map.IsLiquid(l.Key)).ToList())
        {
            var dries = kinds(id)?.Dries;
            if (substances.StatesOf(dries?.Into ?? id) is not { Vapor: { } vapor } states) continue;
            double most = states.MostVapor(patch.Holds.Temperature, standardPressure);
            double have = pressure > 0.0 ? most * map.Rules.OutdoorDamp : 0.0;
            if (most <= have) continue;

            double leaves = dries is { Leaves.Length: > 0 } ? Math.Clamp(dries.LeavesShare, 0f, 0.99f) : 0.0;
            double kg = speed * (most - have) * litres / liquid;
            double perLitre = substances[id].KgPerLitre, used = Math.Min(litres, kg / (1.0 - leaves) / perLitre);
            if (litres - used < SpillMap.Least) used = litres;
            kg = used * perLitre * (1.0 - leaves);

            patch.Holds.Add(id, -used);
            if (leaves > 0.0) patch.Holds.Add(dries!.Leaves, used * perLitre * leaves / substances[dries.Leaves].KgPerLitre);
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
}

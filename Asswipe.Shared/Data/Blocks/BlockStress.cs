using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>What pressure does to blocks. A block feels the difference between its sides, and damage and heat make it hold less.</summary>
public static class BlockStress
{
    /// <summary>How whole (0..1) something is after some seconds. It holds less the more damaged it is, so damage speeds up.</summary>
    /// <param name="holds">kPa it holds while whole.</param>
    public static double After(double integrity, double pressure, double holds, double seconds, BlockRulesPrototype rules)
    {
        double times = pressure / Math.Max(1e-6, holds * integrity);
        if (times <= 1.0) return integrity;
        return times >= rules.BreaksAt ? 0.0 : Math.Max(0.0, integrity - rules.DamagePerSecond * (times - 1.0) * seconds);
    }

    /// <summary>The kPa between the two sides of a patch that differ most.</summary>
    public static double On(BlockPatch patch, AirMap air, in Surroundings outside, double standardPressure)
    {
        if (patch.PushedBy.Length < 2) return 0.0;
        double low = double.MaxValue, high = 0.0;
        foreach (int id in patch.PushedBy)
        {
            double pressure = air.Find(id)?.Pressure(standardPressure) ?? outside.Air.Fills / GasMix.LitresPerCubicMetre * standardPressure;
            low = Math.Min(low, pressure);
            high = Math.Max(high, pressure);
        }
        return high - low;
    }

    /// <summary>kPa a whole block of a type holds at a temperature, at the least.</summary>
    public static double Holds(BlockPrototype kind, double temperature)
    {
        const double cool = 20.0; // C it is given for
        double hot = Math.Max(0.0, temperature - cool) / Math.Max(1.0, kind.HalfAsStrongAt - cool);
        return kind.MostPressure * Math.Max(0.05, 1.0 - 0.5 * hot);
    }

    /// <summary>Goes over every patch and calls <paramref name="damage"/> with each block that lost some, and how whole it is now.</summary>
    public static void Step(PatchMap patches, BlockGrid grid, AirMap air, RoomAirPrototype settings, BlockRulesPrototype rules, in Surroundings outside,
        double seconds, Action<BlockCell, double> damage)
    {
        foreach (var patch in patches.Patches)
        {
            if (!patch.Seals || patch.Kind.MostPressure <= 0f) continue;
            double pressure = On(patch, air, outside, settings.StandardPressure), holds = Holds(patch.Kind, patch.Temperature);
            if (pressure <= holds * patch.Cells.Min(grid.IntegrityAt)) continue;
            foreach (var cell in patch.Cells)
            {
                double before = grid.IntegrityAt(cell), after = After(before, pressure, holds * Luck(cell, rules), seconds, rules);
                if (after < before) damage(cell, after);
            }
        }
    }

    /// <summary>How much more than its type says this one block holds: always the same for a cell.</summary>
    private static double Luck(BlockCell cell, BlockRulesPrototype rules)
    {
        uint mixed = (uint)(cell.X * 73856093 ^ cell.Y * 19349663 ^ cell.Z * 83492791) * 2654435769u;
        return 1.0 + rules.StrengthVaries * (mixed >> 16) / 65536.0;
    }
}

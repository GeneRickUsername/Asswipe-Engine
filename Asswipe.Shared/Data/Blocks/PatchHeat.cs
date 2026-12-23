using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Data.Substances;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>Passes heat between patches of blocks, and between them and the air or space they face. None is made or lost, except to outside.</summary>
public static class PatchHeat
{
    public static void Step(PatchMap patches, AirMap air, RoomAirPrototype settings, BlockRulesPrototype rules, in Surroundings outside, double seconds)
    {
        foreach (var patch in patches.Patches)
            foreach (var (id, area) in patch.Faces)
            {
                double share = Math.Clamp(patch.Kind.HeatShare, 0f, 1f);
                patch.Warm(-HeatTrade.Lost(patch.Temperature, patch.HeatCapacity, area * share, air.Find(id), outside, settings, seconds));
            }

        foreach (var link in patches.Links)
        {
            double apart = Math.Abs(link.A.Temperature - link.B.Temperature);
            if (link.Alike && apart <= rules.SharesHeatWithin)
            {
                patches.Reconsider(link.A);
                patches.Reconsider(link.B);
            }
            if (apart <= settings.EquallyWarm) continue;
            // Half of the way is through the one, half through the other.
            double a = link.A.Kind.Conducts, b = link.B.Kind.Conducts;
            if (a <= 0.0 || b <= 0.0) continue;
            double passed = Warmth.Passed(2.0 * a * b / (a + b) / 1000.0 * link.Edges, link.A.Temperature, link.A.HeatCapacity,
                link.B.Temperature, link.B.HeatCapacity, seconds);
            link.A.Warm(-passed);
            link.B.Warm(passed);
        }
        patches.Refresh();
    }
}

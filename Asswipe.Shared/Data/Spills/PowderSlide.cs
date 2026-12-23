using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Spills;

/// <summary>How powder moves in a <see cref="SpillMap"/>: it falls, sinks through liquid and slides where a heap is too steep.</summary>
internal sealed class PowderSlide(SpillMap map)
{
    private static readonly BlockSide[] Around = [BlockSide.West, BlockSide.East, BlockSide.North, BlockSide.South];

    /// <summary>Height (m) that a heap can lose from one cell to the next and stay put.</summary>
    private double Slope => Math.Tan(map.Rules.PowderSlope * Math.PI / 180.0);

    /// <summary>What leaves this patch in this step.</summary>
    public void Plan(SpillPatch patch, List<SpillFlow> flows)
    {
        double powder = map.Powder(patch);
        if (powder <= map.Rules.Settled) return;
        if (patch.Afloat && map.Ground.Floor(patch.Cell) == null)
        {
            var down = patch.Cell.Next(BlockSide.Down);
            double room = map.Lying(down) is { } below ? SpillMap.Free(below) : SpillMap.LitresPerCell;
            if (room > map.Rules.Settled)
            {
                flows.Add(new SpillFlow(patch, down, Math.Min(room, powder), Powder: true));
                patch.Awake = true;
                return;
            }
        }

        var above = map.OnTop(patch);
        if (above != null && map.Powder(above) <= map.Rules.Settled) above = null;
        double top = Top(patch), bottom = Bottom(patch), all = 0.0;
        int first = flows.Count;
        foreach (var side in Around)
        {
            if (!map.Ground.Open(patch.Cell, side)) continue;
            if (above != null && map.Ground.Open(above.Cell, side)) continue; // what lies on top goes first
            var to = patch.Cell.Next(side);
            double there = Surface(to), over = top - there - Slope;
            // Over an edge the heap ends at the edge, half a cell away.
            if (there < bottom) over = Math.Min(over, top - bottom - Slope * 0.5);
            double litres = over * SpillMap.LitresPerCell;
            if (litres <= map.Rules.Settled) continue;
            litres *= map.Rules.Spread;
            flows.Add(new SpillFlow(patch, to, litres, Powder: true));
            all += litres;
        }
        if (all <= powder) return;
        for (int i = first; i < flows.Count; i++) flows[i] = flows[i] with { Litres = flows[i].Litres * powder / all };
    }

    /// <summary>Powder on top of a cell with liquid in it trades places with the liquid.</summary>
    public bool Sink(SpillPatch patch)
    {
        if (!patch.Afloat || !map.Ground.Open(patch.Cell, BlockSide.Down) || map.Lying(patch.Cell.Next(BlockSide.Down)) is not { } below) return false;
        double litres = Math.Min(map.Powder(patch), map.Liquid(below));
        if (litres <= map.Rules.Settled) return false;
        var powder = map.TakePowder(patch, litres);
        patch.Holds.Add(map.TakeLiquid(below, litres));
        below.Holds.Add(powder);
        map.Touch(below);
        return true;
    }

    /// <summary>How high the powder in a patch stands (m).</summary>
    private double Top(SpillPatch patch) => patch.Cell.Y + patch.At.Y + map.Powder(patch) / SpillMap.LitresPerCell;

    /// <summary>The floor under a heap (m).</summary>
    private double Bottom(SpillPatch patch)
    {
        while (patch.Afloat && map.Lying(patch.Cell.Next(BlockSide.Down)) is { } below) patch = below;
        return patch.Cell.Y + patch.At.Y;
    }

    /// <summary>How high something that comes into a cell would land (m).</summary>
    private double Surface(BlockCell cell)
    {
        for (int fallen = 0; fallen <= map.Rules.MostFall; fallen++, cell = cell.Next(BlockSide.Down))
        {
            if (map.Lying(cell) is { } patch && (!patch.Afloat || map.Powder(patch) > 0.0)) return Top(patch);
            if (map.Ground.Floor(cell) is { } floor) return cell.Y + floor;
        }
        return double.NegativeInfinity;
    }
}

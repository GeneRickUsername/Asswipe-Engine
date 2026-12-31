using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Substances;

namespace Asswipe.Shared.Data.Spills;

/// <summary>
/// What tools do to the mess: soak it up, drag it along, scoop it and pour it. Everything that leaves a patch is in the tool
/// or in another patch afterwards. <paramref name="place"/> finds the surface at a world point.
/// </summary>
public sealed class Cleaning(SubstanceCatalog substances, Func<Vector3D<double>, Vector3, SpillPlace?> place)
{
    /// <summary>A stroke is worked through in steps this long (m).</summary>
    private const float StepLength = 0.1f;
    /// <summary>m² that even the last drop covers, and litres so few that they come along with the rest.</summary>
    private const double SmallestArea = 0.01, Scraps = 0.0005;
    /// <summary>A tool works on surfaces that face at least this much (cosine) the way it is held.</summary>
    private const float Alike = 0.7f;
    /// <summary>How far (m) out of the head's plane a patch can lie.</summary>
    private const float MostApart = 0.3f;
    /// <summary>The room, as a share of what it holds, that a scoop needs to go on scooping.</summary>
    private const double WorthScooping = 0.1;

    /// <summary>One stroke. Returns whether anything moved.</summary>
    public bool Use(in CleaningStroke stroke, in CleaningToolComponent tool, ref FluidVesselComponent vessel, ref bool pours)
    {
        if (tool.Kind == CleaningKind.Scoop) return Scoop(stroke, tool, ref vessel, ref pours);
        Vector3 way = (stroke.To - stroke.From).ToFloat();
        float length = way.Length();
        int steps = Math.Max(1, (int)MathF.Ceiling(length / StepLength));
        // Held still it works on what is right under it.
        double area = tool.Width * (length > 0f ? length / steps : tool.Width * MathF.Min(1f, stroke.Seconds));
        double most = tool.Speed * stroke.Seconds / steps;
        bool moved = false;
        for (int i = 0; i < steps; i++)
        {
            if (place(stroke.From + (way * ((i + 0.5f) / steps)).ToDouble(), stroke.Normal) is not { } here) continue;
            if (tool.Kind == CleaningKind.Mop)
            {
                moved |= Soak(here, tool, ref vessel, area, most);
                moved |= Leave(here, tool, ref vessel, area);
            }
            if (length > 0f && place(stroke.To, stroke.Normal) is { } to)
                moved |= Drag(here, to, tool, area, tool.Kind == CleaningKind.Broom ? 1.0 : tool.Drags);
        }
        return moved;
    }

    /// <summary>The patches under the head: those of its cell, and small ones just over the edge of the next.</summary>
    private static List<SpillPatch> Under(in SpillPlace here, float width)
    {
        var found = new List<SpillPatch>();
        for (int s = -1; s < CardinalSides.Count; s++)
            foreach (var patch in here.Map.At(s < 0 ? here.Cell : here.Cell.Next((CardinalSide)s)))
            {
                if (Vector3.Dot(patch.Normal, here.Normal) < Alike) continue;
                double covers = Covers(here.Map, patch);
                // Counted from the cell, so that it is as exact anywhere.
                Vector3 off = here.At - patch.At - new Vector3(patch.Cell.X - here.Cell.X, patch.Cell.Y - here.Cell.Y, patch.Cell.Z - here.Cell.Z);
                float apart = Vector3.Dot(off, patch.Normal);
                bool whole = covers >= 1.0;
                if (whole ? s < 0 : MathF.Abs(apart) <= MostApart && (off - patch.Normal * apart).Length() <= Math.Sqrt(covers / Math.PI) + width * 0.5f) found.Add(patch);
            }
        return found;
    }

    /// <summary>m² of the cell that a patch covers.</summary>
    private static double Covers(SpillMap map, SpillPatch patch) =>
        Math.Clamp(patch.Holds.Total / Math.Max(1e-3, map.Thickness(patch)), SmallestArea, 1.0);

    /// <summary>The part of <paramref name="litres"/> that a pass over <paramref name="area"/> takes along.</summary>
    private static double Caught(SpillMap map, SpillPatch patch, double litres, double area, float thorough)
    {
        double some = litres * (1.0 - Math.Exp(-area * thorough / Covers(map, patch)));
        return litres - some < Scraps ? litres : some;
    }

    /// <summary>The fuller it is, the less it takes up.</summary>
    private bool Soak(in SpillPlace here, in CleaningToolComponent tool, ref FluidVesselComponent vessel, double area, double most)
    {
        bool moved = false;
        area *= 1.0 - Math.Pow(Math.Min(1.0, vessel.Total / Math.Max(1e-3, vessel.Capacity)), 4.0);
        foreach (var patch in Under(here, tool.Width))
        {
            double litres = Math.Min(Caught(here.Map, patch, here.Map.Liquid(patch), area, tool.Thorough), Math.Min(most, vessel.Room));
            if (litres <= SpillMap.Least) continue;
            Vessels.Put(ref vessel, here.Map.TakeLiquid(patch, litres), substances);
            here.Map.Touch(patch);
            most -= litres;
            moved = true;
        }
        return moved;
    }

    /// <summary>The fuller it is, the more it leaves behind, until the floor is as wet as it gets.</summary>
    private bool Leave(in SpillPlace here, in CleaningToolComponent tool, ref FluidVesselComponent vessel, double area)
    {
        double held = vessel.Total, litres = held * tool.Leaves * area * held / Math.Max(1e-3, vessel.Capacity);
        if (litres <= SpillMap.Least) return false;
        foreach (var patch in Under(here, tool.Width))
            if (here.Map.Liquid(patch) >= here.Map.Thickness(patch)) return false;
        here.Map.Add(here.Cell, here.At, here.Normal, Vessels.Take(ref vessel, litres, substances));
        return true;
    }

    /// <summary>Powder rides along in front of the head, so everything right under it goes.</summary>
    private static bool Drag(in SpillPlace here, in SpillPlace to, in CleaningToolComponent tool, double area, double share)
    {
        bool moved = false;
        area = Math.Max(area, tool.Width * tool.Width);
        foreach (var patch in Under(here, tool.Width))
        {
            double litres = Caught(here.Map, patch, here.Map.Powder(patch), area, tool.Thorough) * share;
            if (litres <= SpillMap.Least || to.Map != here.Map) continue;
            to.Map.Add(to.Cell, to.At, to.Normal, here.Map.TakePowder(patch, litres));
            here.Map.Touch(patch); // last, so that a pile swept inside its cell stays the same pile
            moved = true;
        }
        return moved;
    }

    private bool Scoop(in CleaningStroke stroke, in CleaningToolComponent tool, ref FluidVesselComponent vessel, ref bool pours)
    {
        if (place(stroke.To, stroke.Normal) is not { } here) return false;
        var under = Under(here, tool.Width);
        if (stroke.Starts)
        {
            double there = 0.0;
            foreach (var patch in under) there += Scoopable(here.Map, patch, tool, vessel);
            pours = vessel.Total > SpillMap.Least && (there <= Scraps || vessel.Room < vessel.Capacity * WorthScooping);
        }
        double most = tool.Speed * stroke.Seconds;
        if (pours)
        {
            var out_ = Vessels.Take(ref vessel, most, substances);
            return out_.Total > 0.0 && here.Map.Add(here.Cell, here.At, here.Normal, out_) != null;
        }
        bool moved = false;
        foreach (var patch in under)
        {
            double all = Scoopable(here.Map, patch, tool, vessel), litres = Math.Min(all, Math.Min(most, vessel.Room));
            if (litres <= SpillMap.Least) continue;
            double powder = vessel.TakesPowder ? Math.Min(litres, here.Map.Powder(patch)) : 0.0;
            if (powder > 0.0) Vessels.Put(ref vessel, here.Map.TakePowder(patch, powder), substances);
            if (litres > powder) Vessels.Put(ref vessel, here.Map.TakeLiquid(patch, litres - powder), substances);
            here.Map.Touch(patch);
            most -= litres;
            moved = true;
        }
        return moved;
    }

    private static double Scoopable(SpillMap map, SpillPatch patch, in CleaningToolComponent tool, in FluidVesselComponent vessel) =>
        (vessel.TakesPowder ? map.Powder(patch) : 0.0) +
        (vessel.TakesLiquid ? Math.Max(0.0, map.Liquid(patch) - tool.LeastDepth * SpillMap.LitresPerCell) : 0.0);
}

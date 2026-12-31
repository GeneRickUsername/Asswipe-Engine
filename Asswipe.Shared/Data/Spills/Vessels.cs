using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Getting things in and out of a <see cref="FluidVesselComponent"/>. What goes in one place comes out of the other.</summary>
public static class Vessels
{
    public static bool Takes(in FluidVesselComponent vessel, SubstanceState state) =>
        state switch { SubstanceState.Liquid => vessel.TakesLiquid, SubstanceState.Gas => false, _ => vessel.TakesPowder };

    public static GasMix Mix(in FluidVesselComponent vessel, SubstanceCatalog substances)
    {
        var mix = new GasMix(substances, vessel.Temperature);
        foreach (var (id, litres) in vessel.Litres ?? []) mix.Add(id, litres);
        return mix;
    }

    public static void Put(ref FluidVesselComponent vessel, GasMix litres, SubstanceCatalog substances)
    {
        var mix = Mix(vessel, substances);
        mix.Add(litres);
        Set(ref vessel, mix);
    }

    /// <summary>Takes litres out, of everything in proportion, or only of what <paramref name="takes"/> says.</summary>
    public static GasMix Take(ref FluidVesselComponent vessel, double litres, SubstanceCatalog substances, Func<string, bool>? takes = null)
    {
        var taken = new GasMix(substances, vessel.Temperature);
        double all = (vessel.Litres ?? []).Sum(l => takes?.Invoke(l.Key) == false ? 0.0 : l.Value), share = all > 0.0 ? Math.Clamp(litres / all, 0.0, 1.0) : 0.0;
        if (all - litres < SpillMap.Least) share = 1.0;
        var left = new GasMix(substances, vessel.Temperature);
        foreach (var (id, have) in vessel.Litres ?? [])
        {
            double goes = takes?.Invoke(id) == false ? 0.0 : have * share;
            if (goes > 0.0) taken.Add(id, goes);
            if (have > goes) left.Add(id, have - goes);
        }
        Set(ref vessel, left);
        return taken;
    }

    private static void Set(ref FluidVesselComponent vessel, GasMix mix)
    {
        // A new dictionary: a component is copied by value, and the copies must not share it.
        vessel.Litres = mix.Litres.ToDictionary(l => l.Key, l => l.Value, StringComparer.Ordinal);
        vessel.Temperature = mix.Temperature;
    }

    /// <summary>
    /// Uses one on another: empties the tool into the target, or fills the tool from it when the tool is empty. Only as much
    /// as fits, and only what the other one can hold.
    /// </summary>
    public static bool Exchange(ref FluidVesselComponent tool, ref FluidVesselComponent target, SubstanceCatalog substances) =>
        tool.Total > SpillMap.Least ? Move(ref tool, ref target, substances) : Move(ref target, ref tool, substances);

    private static bool Move(ref FluidVesselComponent from, ref FluidVesselComponent to, SubstanceCatalog substances)
    {
        var into = to;
        var moved = Take(ref from, to.Room, substances, id => Takes(into, substances.StateOf(id)));
        if (moved.Total <= 0.0) return false;
        Put(ref to, moved, substances);
        return true;
    }
}

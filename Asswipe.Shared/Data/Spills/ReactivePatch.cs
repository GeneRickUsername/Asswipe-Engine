using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>A puddle as reactions see it.</summary>
public sealed class ReactivePatch(SpillPatch patch, double outsidePressure, SubstanceCatalog substances) : IReactive
{
    public IEnumerable<string> Kinds => patch.Holds.Litres.Keys;
    public int KindsVersion => patch.Holds.KindsVersion;
    public double this[string id] => patch.Holds[id];
    public void Add(string id, double litres)
    {
        if (substances.StateOf(id) != SubstanceState.Gas) patch.Holds.Add(id, litres);
    }
    public double Temperature => patch.Holds.Temperature;
    public double Pressure => outsidePressure;
    public double HeatCapacity => patch.Holds.HeatCapacity;
    public void Warm(double heat) => patch.Holds.Warm(heat);
}

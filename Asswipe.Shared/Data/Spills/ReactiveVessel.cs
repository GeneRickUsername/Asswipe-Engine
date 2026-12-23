using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>What is in a bucket or a mop, as reactions see it. Gas it makes goes into the air around it.</summary>
public sealed class ReactiveVessel(GasMix holds, AirZone? zone, SubstanceCatalog substances, double standardPressure) : IReactive
{
    public IEnumerable<string> Kinds => holds.Litres.Keys;
    public int KindsVersion => holds.KindsVersion;
    public double this[string id] => holds[id];
    public void Add(string id, double litres)
    {
        if (substances.StateOf(id) == SubstanceState.Gas) zone?.Gas.Add(id, litres);
        else holds.Add(id, litres);
    }
    public double Temperature => holds.Temperature;
    public double Pressure => zone?.Pressure(standardPressure) ?? standardPressure;
    public double HeatCapacity => holds.HeatCapacity;
    public void Warm(double heat) => holds.Warm(heat);
}

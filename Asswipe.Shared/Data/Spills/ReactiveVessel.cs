using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Spills;

/// <summary>What is in a bucket or a mop, as reactions see it.</summary>
public sealed class ReactiveVessel(GasMix holds, SubstanceCatalog substances, double standardPressure) : IReactive
{
    public IEnumerable<string> Kinds => holds.Litres.Keys;
    public int KindsVersion => holds.KindsVersion;
    public double this[string id] => holds[id];
    public void Add(string id, double litres)
    {
        if (substances.StateOf(id) != SubstanceState.Gas) holds.Add(id, litres);
    }
    public double Temperature => holds.Temperature;
    public double Pressure => standardPressure;
    public double HeatCapacity => holds.HeatCapacity;
    public void Warm(double heat) => holds.Warm(heat);
}

using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Reactions;

/// <summary>A room's zone. Liquid and powder it makes don't stay in the air: they end up in <paramref name="falls"/>.</summary>
public sealed class ReactiveZone(AirZone zone, SubstanceCatalog substances, GasMix falls, double standardPressure) : IReactive
{
    public IEnumerable<string> Kinds => zone.Gas.Litres.Keys;
    public int KindsVersion => zone.Gas.KindsVersion;
    public double this[string id] => zone.Gas[id];
    public void Add(string id, double litres) => (substances.StateOf(id) == SubstanceState.Gas ? zone.Gas : falls).Add(id, litres);
    public double Temperature => zone.Gas.Temperature;
    public double Pressure => zone.Pressure(standardPressure);
    public double HeatCapacity => zone.Gas.HeatCapacity;
    public void Warm(double heat) => zone.Gas.Warm(heat);
}

public sealed class ReactiveNet(PipeNet net, double standardPressure) : IReactive
{
    public IEnumerable<string> Kinds => net.Gas.Litres.Keys.Concat(net.Rest.Litres.Keys);
    public int KindsVersion => net.Gas.KindsVersion + net.Rest.KindsVersion;
    public double this[string id] => net[id];
    public void Add(string id, double litres) => net.Add(id, litres);
    public double Temperature => net.Temperature;
    public double Pressure => net.Pressure(standardPressure);
    public double HeatCapacity => net.HeatCapacity;
    public void Warm(double heat) => net.Warm(heat);
}

/// <summary>A container in a body, which keeps its temperature by itself.</summary>
public sealed class ReactiveBody(FluidContainer container, double standardPressure) : IReactive
{
    /// <summary>Degrees Celsius inside a living body.</summary>
    private const double BodyTemperature = 37.0;

    public IEnumerable<string> Kinds => container.Contents.Keys;
    public int KindsVersion => 0;
    public double this[string id] => container.Get(id);
    public void Add(string id, double litres) => container.Add(id, (float)litres);
    public double Temperature => BodyTemperature;
    public double Pressure => standardPressure;
    public double HeatCapacity => double.PositiveInfinity;
    public void Warm(double heat) { }
}

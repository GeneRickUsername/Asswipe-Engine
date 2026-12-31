using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Data.Reactions;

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

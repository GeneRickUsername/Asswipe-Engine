namespace Asswipe.Shared.Components.Spills;

/// <summary>An item that holds liquid or powder (<c>- type: FluidVessel</c>): a bucket, a shovel's blade, a mop's head.</summary>
public struct FluidVesselComponent : IComponent
{
    /// <summary>Litres it holds.</summary>
    public float Capacity;
    public bool TakesLiquid, TakesPowder;
    /// <summary>Fluid id -> litres in it.</summary>
    public Dictionary<string, double> Litres;
    /// <summary>Degrees Celsius of what is in it.</summary>
    public double Temperature;

    public FluidVesselComponent()
    {
        Capacity = 1f;
        TakesLiquid = TakesPowder = true;
        Litres = new Dictionary<string, double>(StringComparer.Ordinal);
        Temperature = 20.0;
    }

    public readonly double Total => Litres?.Values.Sum() ?? 0.0;
    public readonly double Room => Math.Max(0.0, Capacity - Total);
}

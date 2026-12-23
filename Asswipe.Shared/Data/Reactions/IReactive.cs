namespace Asswipe.Shared.Data.Reactions;

/// <summary>A container as reactions see it, whatever it is.</summary>
public interface IReactive
{
    IEnumerable<string> Kinds { get; }
    /// <summary>Changes whenever a substance appears or runs out.</summary>
    int KindsVersion { get; }
    double this[string id] { get; }
    /// <summary>Adds litres, or takes them.</summary>
    void Add(string id, double litres);

    /// <summary>Degrees Celsius.</summary>
    double Temperature { get; }
    /// <summary>kPa.</summary>
    double Pressure { get; }
    /// <summary>kJ that warm it by 1 degree.</summary>
    double HeatCapacity { get; }
    /// <summary>Adds heat, or takes it (kJ).</summary>
    void Warm(double heat);
}

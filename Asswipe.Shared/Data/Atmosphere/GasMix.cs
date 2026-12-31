using Asswipe.Shared.Data.Substances;

namespace Asswipe.Shared.Data.Atmosphere;

/// <summary>
/// Litres of each gas, by substance id, and their one temperature. A litre of gas is what fills a litre at the standard
/// pressure and <see cref="Warmth.Normal"/>, so 1 m^3 like that holds 1,000 of them, and half as many is half the pressure.
/// Whatever moves takes its heat along.
/// </summary>
public sealed class GasMix
{
    public const double LitresPerCubicMetre = 1000.0;

    private readonly Dictionary<string, double> _litres = new(StringComparer.Ordinal);
    private readonly SubstanceCatalog _substances;
    private double _temperature;

    public GasMix(SubstanceCatalog substances, double temperature = Warmth.Normal)
    {
        _substances = substances;
        _temperature = temperature;
    }

    /// <summary>Goes up whenever the mix or its temperature changes.</summary>
    public int Version { get; private set; }

    /// <summary>Goes up when a gas appears or runs out.</summary>
    public int KindsVersion { get; private set; }

    public IReadOnlyDictionary<string, double> Litres => _litres;
    public double Total => _litres.Values.Sum();

    /// <summary>Litres it fills at the standard pressure, as warm as it is.</summary>
    public double Fills => Total * Warmth.Kelvin(_temperature) / Warmth.Kelvin(Warmth.Normal);

    /// <summary>Degrees Celsius. In an empty mix it is what gas added without its own temperature will have.</summary>
    public double Temperature
    {
        get => _temperature;
        set
        {
            value = Math.Max(value, -Warmth.ZeroCelsius);
            if (value == _temperature) return;
            _temperature = value;
            Version++;
        }
    }

    /// <summary>kJ that warm it by 1 degree.</summary>
    public double HeatCapacity
    {
        get
        {
            double sum = 0.0;
            foreach (var (id, litres) in _litres) sum += litres * _substances[id].HeatPerLitre;
            return sum;
        }
    }

    /// <summary>kJ in it, counted from 0 C and from liquid for what can be one.</summary>
    public double Heat => HeatCapacity * _temperature + _litres.Sum(l => l.Value * _substances[l.Key].KgPerLitre * _substances[l.Key].StoredPerKg);

    public double this[string gas] => _litres.GetValueOrDefault(gas);

    /// <summary>Adds (or takes, down to none) litres of a gas, as warm as the rest, and returns how much it really changed.</summary>
    public double Add(string gas, double litres)
    {
        double had = this[gas];
        double now = Math.Max(0.0, had + litres);
        if (now > 0.0) _litres[gas] = now;
        else _litres.Remove(gas);
        if (now != had) Version++;
        if (now > 0.0 != had > 0.0) KindsVersion++;
        return now - had;
    }

    /// <summary>Mixes a share of another mix in: the temperature ends between the two.</summary>
    public void Add(GasMix other, double share = 1.0)
    {
        double here = HeatCapacity, comes = other.HeatCapacity * share;
        foreach (var (gas, litres) in other._litres) Add(gas, litres * share);
        if (here + comes > 0.0) Temperature = here > 0.0 ? _temperature + (other._temperature - _temperature) * comes / (here + comes) : other._temperature;
    }

    /// <summary>Adds heat, or takes it (kJ). An empty mix holds none.</summary>
    public void Warm(double heat)
    {
        if (HeatCapacity is > 0.0 and var capacity) Temperature += heat / capacity;
    }

    /// <summary>Takes this share of every gas out, as a mix of its own.</summary>
    public GasMix Take(double share)
    {
        share = Math.Clamp(share, 0.0, 1.0);
        var taken = new GasMix(_substances, _temperature);
        foreach (var gas in _litres.Keys.ToArray())
        {
            double litres = _litres[gas] * share;
            taken.Add(gas, litres);
            Add(gas, -litres);
        }
        return taken;
    }

    /// <summary>Takes up to this many litres of one gas out, as a mix of its own.</summary>
    public GasMix Take(string gas, double litres)
    {
        var taken = new GasMix(_substances, _temperature);
        taken.Add(gas, -Add(gas, -litres));
        return taken;
    }

    /// <summary>What <paramref name="volume"/> m^3 hold at a pressure and temperature, from shares of each gas.</summary>
    public static GasMix Filling(SubstanceCatalog substances, double volume, IReadOnlyDictionary<string, float> shares, double pressure, double standardPressure,
        double temperature = Warmth.Normal)
    {
        var mix = new GasMix(substances, temperature);
        double all = shares.Values.Sum(s => (double)s);
        if (all <= 0.0 || pressure <= 0.0) return mix;
        double litres = volume * LitresPerCubicMetre * pressure / standardPressure * Warmth.Kelvin(Warmth.Normal) / Warmth.Kelvin(temperature);
        foreach (var (gas, share) in shares) mix.Add(gas, litres * share / all);
        return mix;
    }
}

namespace Asswipe.Shared.Blocks;

/// <summary>
/// Litres of each gas, by substance id. A litre of gas is what fills a litre at the standard pressure, so 1 m^3 at that
/// pressure holds 1,000 of them, and half as many is half the pressure.
/// </summary>
public sealed class GasMix
{
    public const double LitresPerCubicMetre = 1000.0;

    private readonly Dictionary<string, double> _litres = new(StringComparer.Ordinal);

    /// <summary>Goes up whenever the mix changes.</summary>
    public int Version { get; private set; }

    public IReadOnlyDictionary<string, double> Litres => _litres;
    public double Total => _litres.Values.Sum();

    public double this[string gas] => _litres.GetValueOrDefault(gas);

    /// <summary>Adds (or takes, down to none) litres of a gas and returns how much it really changed.</summary>
    public double Add(string gas, double litres)
    {
        double had = this[gas];
        double now = Math.Max(0.0, had + litres);
        if (now > 0.0) _litres[gas] = now;
        else _litres.Remove(gas);
        if (now != had) Version++;
        return now - had;
    }

    public void Add(GasMix other, double share = 1.0)
    {
        foreach (var (gas, litres) in other._litres) Add(gas, litres * share);
    }

    /// <summary>Takes this share of every gas out, as a mix of its own.</summary>
    public GasMix Take(double share)
    {
        share = Math.Clamp(share, 0.0, 1.0);
        var taken = new GasMix();
        foreach (var gas in _litres.Keys.ToArray())
        {
            double litres = _litres[gas] * share;
            taken.Add(gas, litres);
            Add(gas, -litres);
        }
        return taken;
    }

    /// <summary>What <paramref name="volume"/> m^3 hold at a pressure, from shares of each gas.</summary>
    public static GasMix Filling(double volume, IReadOnlyDictionary<string, float> shares, double pressure, double standardPressure)
    {
        var mix = new GasMix();
        double all = shares.Values.Sum(s => (double)s);
        if (all <= 0.0 || pressure <= 0.0) return mix;
        foreach (var (gas, share) in shares) mix.Add(gas, volume * LitresPerCubicMetre * pressure / standardPressure * share / all);
        return mix;
    }
}

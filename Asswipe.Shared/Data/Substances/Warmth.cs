namespace Asswipe.Shared.Data.Substances;

/// <summary>Temperatures are degrees Celsius everywhere, heat is kJ.</summary>
public static class Warmth
{
    /// <summary>0 C in kelvin.</summary>
    public const double ZeroCelsius = 273.15;

    /// <summary>The temperature at which a litre of gas fills a litre at normal pressure.</summary>
    public const double Normal = 15.0;

    public static double Kelvin(double celsius) => celsius + ZeroCelsius;

    /// <summary>
    /// kJ that go from one thing to another in some seconds. They get closer ever slower and never pass each other, however
    /// long the step is.
    /// </summary>
    /// <param name="passes">kW for each degree between them.</param>
    /// <param name="from">Heat capacity (kJ per degree) of the first; infinity for one that never changes.</param>
    public static double Passed(double passes, double fromTemperature, double from, double toTemperature, double to, double seconds)
    {
        if (from <= 0.0 || to <= 0.0) return 0.0;
        double both = 1.0 / (1.0 / from + 1.0 / to);
        return (fromTemperature - toTemperature) * both * (1.0 - Math.Exp(-passes * seconds / both));
    }
}

using Asswipe.Shared.Prototypes.Reactions;

namespace Asswipe.Shared.Data.Reactions;

/// <summary>A <see cref="ReactionPrototype"/> between exact substances. One that needs a tag becomes one of these for each fluid that has it.</summary>
public sealed class Reaction
{
    internal Reaction(ReactionPrototype kind, (string Id, double Litres)[] needs, (string Id, double Litres)[] makes) => (Kind, Needs, Makes) = (kind, needs, makes);

    public ReactionPrototype Kind { get; }
    public IReadOnlyList<(string Id, double Litres)> Needs { get; }
    public IReadOnlyList<(string Id, double Litres)> Makes { get; }

    /// <summary>How many times faster than its rate it goes at this heat and pressure. 0: not at all.</summary>
    /// <param name="lit">Something set it off.</param>
    public double Speed(double temperature, double pressure, double standardPressure, bool lit)
    {
        if (temperature < Kind.MinTemperature && !lit || temperature > Kind.MaxTemperature || pressure < Kind.MinPressure || pressure > Kind.MaxPressure) return 0.0;
        double speed = 1.0;
        if (Kind.DoublesEvery > 0f) speed = Math.Min(Kind.MostSpeed, Math.Pow(2.0, (temperature - Kind.RateAt) / Kind.DoublesEvery));
        if (Kind.PressurePower != 0f) speed *= Math.Pow(Math.Max(0.0, pressure) / standardPressure, Kind.PressurePower);
        return speed;
    }
}

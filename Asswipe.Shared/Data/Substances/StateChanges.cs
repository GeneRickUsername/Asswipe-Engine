using Asswipe.Shared.Data.Atmosphere;

namespace Asswipe.Shared.Data.Substances;

/// <summary>
/// Freezing, melting, boiling and condensing in one closed container. The balance is found at once from what is in it and
/// how much heat that holds, so nothing flickers between two states, and no mass or heat is made or lost.
/// </summary>
public static class StateChanges
{
    /// <summary>kg of one liquid in each of its states.</summary>
    private struct Held
    {
        public double Solid, Liquid, Vapor;
        public readonly double All => Solid + Liquid + Vapor;
    }

    /// <param name="gas">Gases in it, and <paramref name="rest"/> what isn't gas. Both have the same temperature.</param>
    /// <param name="volume">Litres of room.</param>
    public static void Settle(GasMix gas, GasMix rest, double volume, SubstanceCatalog substances, double standardPressure)
    {
        var kinds = gas.Litres.Keys.Concat(rest.Litres.Keys).Select(substances.StatesOf).OfType<SubstanceStates>().Distinct().ToArray();
        if (kinds.Length == 0) return;

        double temperature = gas.Temperature;
        double others = gas.HeatCapacity + rest.HeatCapacity, free = volume - rest.Total, heat = 0.0;
        var had = new Held[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
        {
            var (liquid, solid, vapor) = (kinds[i].Liquid, kinds[i].Solid, kinds[i].Vapor);
            had[i].Liquid = rest[liquid.Id] * liquid.KgPerLitre;
            if (solid != null) had[i].Solid = rest[solid.Id] * solid.KgPerLitre;
            if (vapor != null) had[i].Vapor = gas[vapor.Id] * vapor.KgPerLitre;
            free += Litres(kinds[i], had[i]);
            others -= Capacity(kinds[i], had[i]);
            heat += Capacity(kinds[i], had[i]) * temperature + Stored(kinds[i], had[i]);
        }
        others = Math.Max(0.0, others);
        heat += others * temperature;

        // The warmer it is, the more heat it holds: close in on the temperature that holds this much.
        Held[] cold = new Held[kinds.Length], warm = new Held[kinds.Length], middle = new Held[kinds.Length];
        double low = temperature, high = temperature, coldHeat, warmHeat;
        for (double step = 0.5; (coldHeat = At(low = Math.Max(-Warmth.ZeroCelsius, temperature - step), cold)) > heat && low > -Warmth.ZeroCelsius;) step *= 4.0;
        for (double step = 0.5; (warmHeat = At(high = temperature + step, warm)) < heat && step < 1e6;) step *= 4.0;
        while (high - low > 1e-9)
        {
            double at = (low + high) / 2.0;
            if (at <= low || at >= high) break;
            double holds = At(at, middle);
            if (holds > heat) { (high, warmHeat) = (at, holds); (warm, middle) = (middle, warm); }
            else { (low, coldHeat) = (at, holds); (cold, middle) = (middle, cold); }
        }

        // At a freezing point the two sides differ by all the heat of freezing: it is partly the one, partly the other.
        double share = warmHeat > coldHeat ? Math.Clamp((heat - coldHeat) / (warmHeat - coldHeat), 0.0, 1.0) : 0.0;
        double capacity = others;
        for (int i = 0; i < kinds.Length; i++)
        {
            var now = new Held
            {
                Solid = cold[i].Solid + (warm[i].Solid - cold[i].Solid) * share,
                Liquid = cold[i].Liquid + (warm[i].Liquid - cold[i].Liquid) * share,
                Vapor = cold[i].Vapor + (warm[i].Vapor - cold[i].Vapor) * share,
            };
            var (liquid, solid, vapor) = (kinds[i].Liquid, kinds[i].Solid, kinds[i].Vapor);
            rest.Add(liquid.Id, now.Liquid / liquid.KgPerLitre - rest[liquid.Id]);
            if (solid != null) rest.Add(solid.Id, now.Solid / solid.KgPerLitre - rest[solid.Id]);
            if (vapor != null) gas.Add(vapor.Id, now.Vapor / vapor.KgPerLitre - gas[vapor.Id]);
            capacity += Capacity(kinds[i], now);
            heat -= Stored(kinds[i], now);
        }
        gas.Temperature = rest.Temperature = heat / capacity;

        // What it would be like at a temperature, and the heat that takes.
        double At(double t, Held[] into)
        {
            double room = free;
            for (int i = 0; i < kinds.Length; i++)
            {
                bool frozen = kinds[i].Solid != null && t < kinds[i].FreezesAt;
                into[i] = frozen ? new Held { Solid = had[i].All } : new Held { Liquid = had[i].All };
                room -= Litres(kinds[i], into[i]);
            }
            room = Math.Max(0.0, room);
            double sum = others * t;
            for (int i = 0; i < kinds.Length; i++)
            {
                if (kinds[i].Vapor != null)
                {
                    // Ice hardly evaporates. Only the vapor already there stays over it.
                    bool frozen = into[i].Solid > 0.0;
                    double most = frozen && had[i].Liquid <= 0.0 ? had[i].Vapor : had[i].All;
                    double vapor = Math.Min(most, kinds[i].MostVapor(t, standardPressure) * room);
                    into[i].Vapor = vapor;
                    if (frozen) into[i].Solid -= vapor;
                    else into[i].Liquid -= vapor;
                }
                sum += Capacity(kinds[i], into[i]) * t + Stored(kinds[i], into[i]);
            }
            return sum;
        }
    }

    /// <summary>Litres of room its liquid and solid take.</summary>
    private static double Litres(SubstanceStates kind, in Held held) =>
        held.Liquid / kind.Liquid.KgPerLitre + (kind.Solid != null ? held.Solid / kind.Solid.KgPerLitre : 0.0);

    private static double Capacity(SubstanceStates kind, in Held held) =>
        held.Liquid * kind.Liquid.HeatPerKg + held.Solid * (kind.Solid?.HeatPerKg ?? 0.0) + held.Vapor * (kind.Vapor?.HeatPerKg ?? 0.0);

    private static double Stored(SubstanceStates kind, in Held held) =>
        held.Solid * (kind.Solid?.StoredPerKg ?? 0.0) + held.Vapor * (kind.Vapor?.StoredPerKg ?? 0.0);
}

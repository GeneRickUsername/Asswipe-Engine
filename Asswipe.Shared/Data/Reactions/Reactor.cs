namespace Asswipe.Shared.Data.Reactions;

/// <summary>Runs reactions in one container. Nothing goes below zero, and reactions that want the same thing get the same share of it.</summary>
public static class Reactor
{
    /// <summary>Fewer batches than this are as good as none.</summary>
    private const double Least = 1e-7;

    /// <param name="ran">Called with each reaction that ran and how many batches of it.</param>
    public static void Step(IReactive mix, ReactionState state, ReactionCatalog catalog, double standardPressure, double seconds, Action<Reaction, double>? ran = null) =>
        Step(mix, state.Possible(mix, catalog), state.Lit, standardPressure, seconds, ran);

    /// <param name="lit">Reactions that were set off. One is taken out once it has nothing left.</param>
    public static void Step(IReactive mix, Reaction[] possible, HashSet<Reaction>? lit, double standardPressure, double seconds, Action<Reaction, double>? ran = null)
    {
        if (possible.Length == 0) return;
        double[]? wants = null;
        double temperature = mix.Temperature, pressure = mix.Pressure;
        for (int i = 0; i < possible.Length; i++)
        {
            var reaction = possible[i];
            bool burning = lit?.Contains(reaction) == true;
            double speed = reaction.Speed(temperature, pressure, standardPressure, burning);
            if (speed <= 0.0) continue;
            double most = Most(mix, reaction);
            if (most <= Least) { if (burning) lit!.Remove(reaction); continue; }
            if (reaction.Kind.StartsWith.Length > 0) lit?.Add(reaction);

            double batches = most * Math.Clamp(reaction.Kind.Rate * speed * seconds, 0.0, 1.0);
            // It stops where it would leave the heat it runs in.
            double heat = reaction.Kind.Heat, limit = heat > 0.0 ? reaction.Kind.HeatsTo : reaction.Kind.MinTemperature;
            if (heat != 0.0 && double.IsFinite(limit)) batches = Math.Min(batches, Math.Max(0.0, (limit - temperature) / heat * mix.HeatCapacity));
            if (batches > Least) (wants ??= new double[possible.Length])[i] = batches;
        }
        if (wants == null) return;

        // What is wanted of each substance in all, before any of it is taken.
        var wanted = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < possible.Length; i++)
            foreach (var (id, litres) in possible[i].Needs) wanted[id] = wanted.GetValueOrDefault(id) + wants[i] * litres;
        var shares = wanted.ToDictionary(w => w.Key, w => w.Value > 0.0 ? Math.Min(1.0, mix[w.Key] / w.Value) : 1.0, StringComparer.Ordinal);

        double warms = 0.0;
        for (int i = 0; i < possible.Length; i++)
        {
            var reaction = possible[i];
            double batches = wants[i] * reaction.Needs.Min(n => shares[n.Id]);
            if (batches <= 0.0) continue;
            foreach (var (id, litres) in reaction.Needs) mix.Add(id, -batches * litres);
            foreach (var (id, litres) in reaction.Makes) mix.Add(id, batches * litres);
            warms += batches * reaction.Kind.Heat;
            ran?.Invoke(reaction, batches);
        }
        if (warms != 0.0) mix.Warm(warms);
    }

    /// <summary>Sets off what starts with this (Spark) and has everything it needs. False when nothing does.</summary>
    public static bool Start(IReactive mix, ReactionState state, ReactionCatalog catalog, string with)
    {
        bool any = false;
        foreach (var reaction in state.Possible(mix, catalog))
            if (reaction.Kind.StartsWith == with && Most(mix, reaction) > Least) any |= state.Lit.Add(reaction);
        return any;
    }

    private static double Most(IReactive mix, Reaction reaction)
    {
        double most = double.MaxValue;
        foreach (var (id, litres) in reaction.Needs) most = Math.Min(most, mix[id] / litres);
        return most;
    }
}

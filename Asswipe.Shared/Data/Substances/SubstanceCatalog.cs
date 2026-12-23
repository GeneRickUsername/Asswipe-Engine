using System.Collections.Concurrent;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Data.Substances;

/// <summary>What containers need to know of one substance. A litre of gas is one at normal pressure and <see cref="Warmth.Normal"/>.</summary>
/// <param name="HeatPerKg">kJ to warm 1 kg by 1 degree.</param>
/// <param name="StoredPerKg">kJ in 1 kg at 0 C, above its own liquid at 0 C: what changing state gives off or takes in.</param>
public sealed record Substance(string Id, SubstanceState State, double KgPerLitre, double HeatPerKg, double StoredPerKg)
{
    public double HeatPerLitre => KgPerLitre * HeatPerKg;
}

/// <summary>A liquid with what it freezes and boils into. Either can be missing.</summary>
public sealed record SubstanceStates(Substance Liquid, Substance? Solid, double FreezesAt, Substance? Vapor, double BoilsAt)
{
    /// <summary>
    /// kg of vapor in a litre of space that holds as much as it can next to the liquid. At <see cref="BoilsAt"/> that is
    /// normal pressure, and the rest of the curve follows from the heat boiling takes (Clausius-Clapeyron).
    /// </summary>
    public double MostVapor(double temperature, double standardPressure)
    {
        if (Vapor == null) return 0.0;
        // Boiling takes less heat the hotter it is: first - slope * kelvin.
        double slope = Liquid.HeatPerKg - Vapor.HeatPerKg, first = Vapor.StoredPerKg + slope * Warmth.ZeroCelsius;
        double boils = Warmth.Kelvin(BoilsAt), kelvin = Math.Max(1.0, Warmth.Kelvin(temperature));
        if (slope > 0.0) kelvin = Math.Min(kelvin, first / slope); // where liquid and vapor become the same
        double gasConstant = standardPressure / (Vapor.KgPerLitre * 1000.0 * Warmth.Kelvin(Warmth.Normal));
        double pressures = Math.Exp((first * (1.0 / boils - 1.0 / kelvin) - slope * Math.Log(kelvin / boils)) / gasConstant);
        return pressures * Vapor.KgPerLitre * Warmth.Kelvin(Warmth.Normal) / kelvin;
    }
}

/// <summary>Fluid prototypes turned into <see cref="Substance"/>s, each worked out once. An unknown one is like water.</summary>
public sealed class SubstanceCatalog
{
    private readonly PrototypeManager _protos;
    private readonly ConcurrentDictionary<string, Substance> _substances = new(StringComparer.Ordinal);
    private readonly Lazy<Dictionary<string, SubstanceStates>> _states;

    public SubstanceCatalog(PrototypeManager protos)
    {
        _protos = protos;
        _states = new(FindStates);
    }

    public Substance this[string id] => _substances.TryGetValue(id, out var known) ? known : _substances.GetOrAdd(id, Read);

    public SubstanceState StateOf(string id) => this[id].State;

    /// <summary>The liquid this is, freezes from or boils from. Null: it never changes state.</summary>
    public SubstanceStates? StatesOf(string id) => _states.Value.GetValueOrDefault(id);

    private Substance Read(string id)
    {
        var kind = _protos.TryIndex<FluidPrototype>(id) ?? new FluidPrototype();
        double stored = 0.0;
        if (_states.Value.TryGetValue(id, out var states))
            stored = id == states.Solid?.Id ? states.Solid.StoredPerKg : id == states.Vapor?.Id ? states.Vapor.StoredPerKg : 0.0;
        return new Substance(id, kind.State, Math.Max(1e-9, kind.Density), Math.Max(1e-3, kind.HeatCapacity), stored);
    }

    private Dictionary<string, SubstanceStates> FindStates()
    {
        var found = new Dictionary<string, SubstanceStates>(StringComparer.Ordinal);
        foreach (var kind in _protos.EnumeratePrototypes<FluidPrototype>().Where(f => f.State == SubstanceState.Liquid))
        {
            var solid = Into(kind, kind.Freezes, SubstanceState.Powder, -1.0);
            var vapor = Into(kind, kind.Boils, SubstanceState.Gas, 1.0);
            if (solid == null && vapor == null) continue;
            var liquid = new Substance(kind.ID, kind.State, Math.Max(1e-9, kind.Density), Math.Max(1e-3, kind.HeatCapacity), 0.0);
            var states = new SubstanceStates(liquid, solid, kind.Freezes?.At ?? 0.0, vapor, kind.Boils?.At ?? 0.0);
            foreach (string id in new[] { kind.ID, solid?.Id, vapor?.Id }.OfType<string>())
                if (!found.TryAdd(id, states)) throw new InvalidOperationException($"Fluid '{id}' is a state of two fluids, '{found[id].Liquid.Id}' and '{kind.ID}'.");
        }
        return found;
    }

    private Substance? Into(FluidPrototype from, StateChange? change, SubstanceState state, double sign)
    {
        if (change == null) return null;
        if (_protos.TryIndex<FluidPrototype>(change.Into) is not { } into || into.State != state)
            throw new InvalidOperationException($"Fluid '{from.ID}' turns into '{change.Into}', which is not a known {state} fluid.");
        double stored = (from.HeatCapacity - into.HeatCapacity) * change.At + sign * change.Heat;
        return new Substance(into.ID, state, Math.Max(1e-9, into.Density), Math.Max(1e-3, into.HeatCapacity), stored);
    }
}

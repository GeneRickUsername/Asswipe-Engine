using Asswipe.Shared.Blocks;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Pipes;

/// <summary>
/// Joined pipes: one container with one pressure, however long they are. Whatever it is made for, it can hold solid, liquid
/// and gas at once. The gas fills what room the rest leaves.
/// </summary>
public sealed class PipeNet
{
    private readonly Func<string, SubstanceState> _stateOf;

    internal PipeNet(int id, HashSet<PipePart> parts, double volume, Func<string, SubstanceState> stateOf)
    {
        Id = id;
        Parts = parts;
        Volume = volume;
        Carries = parts.First().Carries;
        _stateOf = stateOf;
    }

    public int Id { get; }
    public SubstanceState Carries { get; }
    public IReadOnlySet<PipePart> Parts { get; }
    /// <summary>Litres of room inside.</summary>
    public double Volume { get; }

    public double CubicMetres => Volume / GasMix.LitresPerCubicMetre;

    /// <summary>Litres of each gas, counted at normal pressure.</summary>
    public GasMix Gas { get; } = new();
    /// <summary>Litres of each liquid and solid.</summary>
    public GasMix Rest { get; } = new();

    /// <summary>Litres left for gas.</summary>
    public double Free => Math.Max(0.0, Volume - Rest.Total);

    /// <summary>kPa. A net without any gas in it has none.</summary>
    public double Pressure(double standardPressure) => PressureAfter(0.0, standardPressure);

    /// <summary>kPa once this many litres of liquid or solid have come in (or, negative, gone).</summary>
    internal double PressureAfter(double litresIn, double standardPressure) =>
        Gas.Total is > 0.0 and var gas ? gas / Math.Max(1e-6, Free - litresIn) * standardPressure : 0.0;

    /// <summary>Share (0..1) of the room inside that is solid.</summary>
    public double SolidShare => Litres(SubstanceState.Powder) / Volume;

    public double this[string id] => _stateOf(id) == SubstanceState.Gas ? Gas[id] : Rest[id];

    /// <summary>Adds (or takes, down to none) litres of a substance and returns how much it really changed.</summary>
    public double Add(string id, double litres) => (_stateOf(id) == SubstanceState.Gas ? Gas : Rest).Add(id, litres);

    /// <summary>Litres of everything in a state.</summary>
    public double Litres(SubstanceState state) =>
        state == SubstanceState.Gas ? Gas.Total : Rest.Litres.Where(l => _stateOf(l.Key) == state).Sum(l => l.Value);

    /// <summary>The substances in a state.</summary>
    internal List<string> In(SubstanceState state) => state == SubstanceState.Gas ? Gas.Litres.Keys.ToList() : Rest.Litres.Keys.Where(id => _stateOf(id) == state).ToList();

    /// <summary>Litres of a state that can still go in before the pressure gets to <paramref name="mostPressure"/> (kPa).</summary>
    public double Room(SubstanceState state, double mostPressure, double standardPressure) => Math.Max(0.0, state == SubstanceState.Gas
        ? Free * mostPressure / standardPressure - Gas.Total
        : Free - Gas.Total * standardPressure / mostPressure);
}

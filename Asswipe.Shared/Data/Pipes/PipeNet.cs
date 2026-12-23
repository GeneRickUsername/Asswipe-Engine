using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Data.Pipes;

/// <summary>
/// Joined pipes: one container with one pressure and one temperature, however long they are. Whatever it is made for, it can
/// hold solid, liquid and gas at once. The gas fills what room the rest leaves.
/// </summary>
public sealed class PipeNet
{
    /// <summary>kPa it takes to press water into no room at all, if it kept up: 1% too much is 22,000 kPa.</summary>
    private const double Stiffness = 2.2e6;

    private readonly SubstanceCatalog _substances;
    private (int Gas, int Others) _settledAt = (-1, -1);

    internal PipeNet(int id, HashSet<PipePart> parts, double volume, SubstanceCatalog substances)
    {
        Id = id;
        Parts = parts;
        Volume = volume;
        Carries = parts.First().Carries;
        _substances = substances;
        Gas = new GasMix(substances);
        Rest = new GasMix(substances);
    }

    public int Id { get; }
    public SubstanceState Carries { get; }
    public IReadOnlySet<PipePart> Parts { get; }
    /// <summary>Litres of room inside.</summary>
    public double Volume { get; }

    public double CubicMetres => Volume / GasMix.LitresPerCubicMetre;

    /// <summary>Litres of each gas, counted at normal pressure. Call <see cref="EvenOut"/> after adding to it.</summary>
    public GasMix Gas { get; }
    /// <summary>Litres of each liquid and solid.</summary>
    public GasMix Rest { get; }
    public ReactionState Reacting { get; } = new();

    /// <summary>Litres left for gas.</summary>
    public double Free => Math.Max(0.0, Volume - Rest.Total);

    /// <summary>Degrees Celsius of everything in it.</summary>
    public double Temperature
    {
        get => Gas.Temperature;
        set => Gas.Temperature = Rest.Temperature = value;
    }

    /// <summary>kJ that warm what is in it by 1 degree.</summary>
    public double HeatCapacity => Gas.HeatCapacity + Rest.HeatCapacity;

    /// <summary>kJ in it, counted as in <see cref="GasMix.Heat"/>.</summary>
    public double Heat => Gas.Heat + Rest.Heat;

    /// <summary>How whole (0..1) it is. Too much pressure wears it down until a part bursts.</summary>
    public double Integrity { get; internal set; } = 1.0;

    /// <summary>kPa. A net without any gas in it has none, until ice needs more room than there is.</summary>
    public double Pressure(double standardPressure) => PressureAfter(0.0, standardPressure);

    /// <summary>kPa once this many litres of liquid or solid have come in (or, negative, gone).</summary>
    internal double PressureAfter(double litresIn, double standardPressure) =>
        (Gas.Fills is > 0.0 and var gas ? gas / Math.Max(1e-6, Free - litresIn) * standardPressure : 0.0)
        + Math.Max(0.0, (Rest.Total + litresIn) / Volume - 1.0) * Stiffness;

    /// <summary>Share (0..1) of the room inside that is solid.</summary>
    public double SolidShare => Litres(SubstanceState.Powder) / Volume;

    /// <summary>Share (0..1) of the room inside that the vapor of liquids would fill at the standard pressure: little until it boils.</summary>
    public double VaporShare => Gas.Total is > 0.0 and var all
        ? Math.Min(Free, Gas.Litres.Where(g => _substances.StatesOf(g.Key) != null).Sum(g => g.Value) / all * Gas.Fills) / Volume
        : 0.0;

    public double this[string id] => MixOf(id)[id];

    /// <summary>Adds (or takes, down to none) litres of a substance, as warm as the rest, and returns how much it really changed.</summary>
    public double Add(string id, double litres) => MixOf(id).Add(id, litres);

    /// <summary>Moves litres of a substance, with its heat, to another net.</summary>
    internal void Give(PipeNet to, string id, double litres)
    {
        to.MixOf(id).Add(MixOf(id).Take(id, litres));
        to.EvenOut();
    }

    /// <summary>Adds heat, or takes it (kJ).</summary>
    public void Warm(double heat)
    {
        if (HeatCapacity is > 0.0 and var capacity) Temperature += heat / capacity;
    }

    /// <summary>Gives gas and the rest one temperature again after something came in.</summary>
    public void EvenOut()
    {
        double gas = Gas.HeatCapacity, rest = Rest.HeatCapacity;
        if (gas + rest > 0.0) Temperature = Rest.Temperature + (Gas.Temperature - Rest.Temperature) * gas / (gas + rest);
    }

    /// <summary>Freezes, melts, boils and condenses what has to. Costs nothing until something changes.</summary>
    public void Settle(double standardPressure)
    {
        if (_settledAt == (Gas.Version, Rest.Version)) return;
        EvenOut();
        StateChanges.Settle(Gas, Rest, Volume, _substances, standardPressure);
        _settledAt = (Gas.Version, Rest.Version);
    }

    private GasMix MixOf(string id) => _substances.StateOf(id) == SubstanceState.Gas ? Gas : Rest;

    /// <summary>Litres of everything in a state.</summary>
    public double Litres(SubstanceState state) =>
        state == SubstanceState.Gas ? Gas.Total : Rest.Litres.Where(l => _substances.StateOf(l.Key) == state).Sum(l => l.Value);

    /// <summary>The substances in a state.</summary>
    internal List<string> In(SubstanceState state) =>
        state == SubstanceState.Gas ? Gas.Litres.Keys.ToList() : Rest.Litres.Keys.Where(id => _substances.StateOf(id) == state).ToList();

    /// <summary>
    /// Litres of a state that can still go in before the pressure gets to <paramref name="mostPressure"/> (kPa). Of a gas,
    /// what it fills as warm as it is (<see cref="GasMix.Fills"/>).
    /// </summary>
    public double Room(SubstanceState state, double mostPressure, double standardPressure) => Math.Max(0.0, state == SubstanceState.Gas
        ? Free * mostPressure / standardPressure - Gas.Fills
        : Free - Gas.Fills * standardPressure / mostPressure);
}

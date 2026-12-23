using Asswipe.Shared.Data.Reactions;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>
/// Air cells merged into one, with one mix of gas: the cells of a <see cref="AirMap.TileSize"/> m tile that air moves
/// between freely. Gas flows from zone to zone, so it takes time to cross a big room.
/// </summary>
public sealed class AirZone
{
    internal AirZone(int id, HashSet<BlockCell> cells, GasMix gas)
    {
        Id = id;
        Cells = cells;
        Gas = gas;
    }

    public int Id { get; }
    public IReadOnlySet<BlockCell> Cells { get; }
    public GasMix Gas { get; }
    public ReactionState Reacting { get; } = new();

    /// <summary>The cell nearest its middle.</summary>
    public BlockCell Middle
    {
        get
        {
            var middle = Cells.Aggregate(System.Numerics.Vector3.Zero, (sum, c) => sum + c.Center) / Cells.Count;
            return Cells.MinBy(c => System.Numerics.Vector3.DistanceSquared(c.Center, middle));
        }
    }

    /// <summary>m^3: every cell that holds air is one.</summary>
    public int Volume => Cells.Count;

    /// <summary>m^3 that liquid takes up. Whoever moves the liquid keeps it.</summary>
    public double Flooded { get; set; }
    /// <summary>m^3 left for the gas.</summary>
    public double Room => Math.Max(0.01, Volume - Flooded);

    /// <summary>It is open to outside through a missing block, or leaks. An open door is not a hole.</summary>
    public bool Holed { get; internal set; }

    /// <summary>kPa.</summary>
    public double Pressure(double standardPressure) => Gas.Fills / (Room * GasMix.LitresPerCubicMetre) * standardPressure;

    /// <summary>What one gas adds to the pressure (kPa).</summary>
    public double Pressure(string gas, double standardPressure) => Gas.Total is > 0.0 and var all ? Pressure(standardPressure) * Gas[gas] / all : 0.0;
}

/// <summary>Where air passes between two zones, or a zone and outside.</summary>
public sealed class AirOpening
{
    internal AirOpening(int a, int b) { A = a; B = b; }

    public int A { get; }
    /// <summary>The other zone, or <see cref="AirMap.Outside"/>.</summary>
    public int B { get; }
    /// <summary>m^2: one for each cell side air can pass, less where it only leaks.</summary>
    public double Area { get; internal set; }
    /// <summary>Only open doors and leaks: the two sides are different rooms.</summary>
    public bool Doorway { get; internal set; } = true;

    /// <summary>Its middle in the grid, and the way from A to B, straight through it.</summary>
    public System.Numerics.Vector3 Middle { get; internal set; }
    public System.Numerics.Vector3 Way { get; internal set; }
    /// <summary>m^3 a second that blow through it, from A to B. Below 0 the other way.</summary>
    public double Flow { get; internal set; }

    /// <summary>The gas on both sides (<see cref="GasMix.Version"/>) when they were last found equal: nothing to do until it changes.</summary>
    internal (int A, int B) EqualAt = (-1, -1);
}

/// <summary>Zones joined without a door between them: what a person would call a room.</summary>
public sealed class Room
{
    internal Room(List<AirZone> zones) { Zones = zones; }

    public IReadOnlyList<AirZone> Zones { get; }
    public int Volume => Zones.Sum(z => z.Volume);
    public bool Holed => Zones.Any(z => z.Holed);
    public double Litres => Zones.Sum(z => z.Gas.Total);
    /// <summary>Average pressure (kPa).</summary>
    public double Pressure(double standardPressure) => Zones.Sum(z => z.Gas.Fills) / (Volume * GasMix.LitresPerCubicMetre) * standardPressure;
}

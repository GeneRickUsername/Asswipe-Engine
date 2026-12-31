namespace Asswipe.Shared.Data.Spills;

/// <summary>What a <see cref="SpillMap"/> lies on. Down is -Y in the map's own coordinates.</summary>
public interface ISpillGround
{
    /// <summary>Whether liquid gets from a cell to the next one.</summary>
    bool Open(SpillCell cell, CardinalSide side);
    /// <summary>How high (0..1 m) the floor in a cell is. Null: there is none, so it falls on.</summary>
    float? Floor(SpillCell cell);
    /// <summary>kPa outside.</summary>
    double OutsidePressure { get; }
    /// <summary>Degrees Celsius of what is on that side of a cell; null when it is not known.</summary>
    double? Temperature(SpillCell cell, CardinalSide side);
    /// <summary>Gives heat (kJ) to what is on that side of a cell.</summary>
    void Warm(SpillCell cell, CardinalSide side, double heat);
}

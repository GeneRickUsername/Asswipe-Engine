using System.Numerics;
using Asswipe.Shared.Physics;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Floors and walls of the world, found with rays where something is spilled.</summary>
public sealed class WorldGround(Func<IWorldQuery?> world, double outsidePressure) : ISpillGround
{
    private const float Slack = 0.05f;
    private const float Knee = 0.1f;

    private readonly Dictionary<SpillCell, float?> _floors = new();
    private readonly Dictionary<(SpillCell, CardinalSide), bool> _open = new();

    public double OutsidePressure => outsidePressure;
    public double? Temperature(SpillCell cell, CardinalSide side) => null;
    public void Warm(SpillCell cell, CardinalSide side, double heat) { }

    public float? Floor(SpillCell cell)
    {
        if (_floors.TryGetValue(cell, out var known)) return known;
        var top = cell.Center with { Y = cell.Y + 1f - 1e-3f };
        return _floors[cell] = world() is { } query && query.RaycastUnderPiles(top, -Vector3.UnitY, 1f + Slack, out var hit) ? Math.Clamp(1f - hit.Distance, 0f, 1f) : null;
    }

    public bool Open(SpillCell cell, CardinalSide side)
    {
        if (side == CardinalSide.Down) return Floor(cell) == null;
        if (_open.TryGetValue((cell, side), out bool known)) return known;
        var from = side == CardinalSide.Up ? cell.Center : cell.Center with { Y = MathF.Min(cell.Y + (Floor(cell) ?? 0f) + Knee, cell.Y + 1f) };
        return _open[(cell, side)] = world()?.RaycastUnderPiles(from, side.Normal(), 1f, out _) != true;
    }
}

using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Physics;

namespace Asswipe.Shared.Data.Spills;

/// <summary>Floors and walls of a map that isn't made of blocks, found with rays where something is spilled.</summary>
public sealed class WorldGround(Func<IWorldQuery?> world, double outsidePressure) : ISpillGround
{
    /// <summary>Floors this much under a cell still count as its own, so one exactly between two cells is found.</summary>
    private const float Slack = 0.05f;
    /// <summary>Height over the floor (m) at which a wall stops liquid.</summary>
    private const float Knee = 0.1f;

    private readonly Dictionary<BlockCell, float?> _floors = new();
    private readonly Dictionary<(BlockCell, BlockSide), bool> _open = new();

    public double OutsidePressure => outsidePressure;
    public AirZone? ZoneAt(BlockCell cell) => null;
    public double? Temperature(BlockCell cell, BlockSide side) => null;
    public void Warm(BlockCell cell, BlockSide side, double heat) { }

    public float? Floor(BlockCell cell)
    {
        if (_floors.TryGetValue(cell, out var known)) return known;
        var top = cell.Center with { Y = cell.Y + 1f - 1e-3f };
        return _floors[cell] = world() is { } query && query.RaycastUnderPiles(top, -Vector3.UnitY, 1f + Slack, out var hit) ? Math.Clamp(1f - hit.Distance, 0f, 1f) : null;
    }

    public bool Open(BlockCell cell, BlockSide side)
    {
        if (side == BlockSide.Down) return Floor(cell) == null;
        if (_open.TryGetValue((cell, side), out bool known)) return known;
        var from = side == BlockSide.Up ? cell.Center : cell.Center with { Y = MathF.Min(cell.Y + (Floor(cell) ?? 0f) + Knee, cell.Y + 1f) };
        return _open[(cell, side)] = world()?.RaycastUnderPiles(from, side.Normal(), 1f, out _) != true;
    }
}

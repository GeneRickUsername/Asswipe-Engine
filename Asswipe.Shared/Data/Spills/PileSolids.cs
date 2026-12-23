using System.Numerics;
using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Spills;

/// <summary>
/// The part of the heaps in one grid that carries weight: a box for each cell, its height in whole steps. It grows step by
/// step, so whoever stands there is lifted instead of buried.
/// </summary>
public sealed class PileSolids
{
    /// <summary>A step counts as full with this part of it missing.</summary>
    private const double Slack = 0.02;

    private readonly Dictionary<BlockCell, Pile> _piles = new();
    private readonly Dictionary<BlockCell, Pile> _wanted = new();

    /// <summary>One box, from the floor to the top, in the cell (0..1 m).</summary>
    public readonly record struct Pile(float Floor, float Top);

    public IReadOnlyDictionary<BlockCell, Pile> Piles => _piles;
    /// <summary>Goes up with every change.</summary>
    public int Revision { get; private set; }

    /// <summary>Says what lies in a cell, before <see cref="Step"/>.</summary>
    public void Want(BlockCell cell, float floor, double powder, float step)
    {
        double most = 1.0 - floor, high = powder / SpillMap.LitresPerCell;
        float top = high >= most * (1.0 - Slack) ? 1f : floor + step * (float)Math.Floor(high / step + Slack);
        if (top <= floor || (_wanted.TryGetValue(cell, out var other) && other.Top >= top)) return;
        _wanted[cell] = new Pile(floor, MathF.Min(1f, top));
    }

    /// <summary>Goes one step nearer to what was wanted since the last call. Heaps sink at once.</summary>
    public void Step(float step)
    {
        bool changed = false;
        foreach (var cell in _piles.Keys.Where(c => !_wanted.ContainsKey(c)).ToList()) changed |= _piles.Remove(cell);
        foreach (var (cell, want) in _wanted)
        {
            bool had = _piles.TryGetValue(cell, out var pile) && pile.Floor == want.Floor;
            // On a full cell it grows from there, so only one that is there already waits its turn.
            if (cell.Next(BlockSide.Down) is var below && _wanted.TryGetValue(below, out var under) && want.Floor <= 0f && under.Top >= 1f
                && !(_piles.TryGetValue(below, out var now) && now.Top >= 1f))
            {
                if (_piles.Remove(cell)) changed = true;
                continue;
            }
            var next = want with { Top = MathF.Min(want.Top, (had ? pile.Top : want.Floor) + step) };
            if (had && next == pile) continue;
            _piles[cell] = next;
            changed = true;
        }
        _wanted.Clear();
        if (changed) Revision++;
    }

    /// <summary>Nearest pile along a ray, in the grid's own coordinates.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float most, out float distance, out Vector3 normal)
    {
        (distance, normal) = (most, Vector3.Zero);
        bool found = false;
        foreach (var (cell, pile) in _piles)
        {
            Vector3 min = cell.Corner + new Vector3(0f, pile.Floor, 0f), max = cell.Corner + new Vector3(1f, pile.Top, 1f);
            if (!Maps.MapMath.RayBox(origin, direction, (min + max) * 0.5f, Quaternion.Identity, (max - min) * 0.5f, distance, out float d, out var n) || d > distance) continue;
            (distance, normal, found) = (d, n, true);
        }
        return found;
    }
}

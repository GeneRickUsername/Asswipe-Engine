using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>A patch of ground that is drawn anew.</summary>
/// <param name="At">Its middle, in the coordinates of its space.</param>
/// <param name="Reach">How far from there it changes the light (m).</param>
public readonly record struct GroundChange(uint Mesh, int Space, Vector3 At, float Reach);

/// <summary>New patches of ground whose light has yet to be traced again. They are worked off over several frames, the nearest first.</summary>
public sealed class GroundChanges
{
    private readonly List<GroundChange> _waiting = [];
    private readonly List<(float Away, GroundChange Change)> _order = [];

    public int Count => _waiting.Count;

    public void Add(in GroundChange change) => _waiting.Add(change);

    public void Clear() => _waiting.Clear();

    /// <summary>Drops what is no longer drawn. Whatever took its place waits here itself.</summary>
    public void Keep(IReadOnlySet<uint> drawn) => _waiting.RemoveAll(c => !drawn.Contains(c.Mesh));

    /// <summary>Works on the changes until that took as many checks as there are for a frame, but at least on one.</summary>
    /// <param name="eye">Where the camera is in each space, null where it sees nothing of it.</param>
    /// <param name="work">Does one, and tells how many checks it took.</param>
    public void Work(int checks, Func<int, Vector3?> eye, Func<GroundChange, int> work)
    {
        if (_waiting.Count == 0) return;
        _order.Clear();
        foreach (var change in _waiting) _order.Add((eye(change.Space) is { } from ? Vector3.Distance(from, change.At) - change.Reach : float.MaxValue, change));
        _order.Sort((a, b) => a.Away.CompareTo(b.Away));
        int done = 0;
        while (done < _order.Count && checks > 0) checks -= Math.Max(1, work(_order[done++].Change));
        _waiting.Clear();
        for (int i = done; i < _order.Count; i++) _waiting.Add(_order[i].Change);
    }
}

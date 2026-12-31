namespace Asswipe.Shared.Machines;

/// <summary>
/// Joins points connected by runs into nodes: everything that touches, directly or through other runs, is one node.
/// Knows nothing about what flows, so wires, and later pipes or shafts, can share it.
/// </summary>
public sealed class WireNodes
{
    private readonly Dictionary<string, string> _parent = new();

    public WireNodes(IEnumerable<(string A, string B)> runs)
    {
        foreach (var (a, b) in runs) _parent[Root(a)] = Root(b);
    }

    /// <summary>One point standing for the whole node <paramref name="point"/> is in.</summary>
    public string Root(string point)
    {
        if (!_parent.TryGetValue(point, out var up)) { _parent[point] = point; return point; }
        return up == point ? point : _parent[point] = Root(up);
    }

    public bool Joined(string a, string b) => Root(a) == Root(b);
}

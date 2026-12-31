using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>A tree of boxes around things that rarely change, so that a ray only looks at those near its path.</summary>
public sealed class BoxTree<T>
{
    private const int LeafSize = 4;

    private readonly record struct Node(Vector3 Min, Vector3 Max, int First, int Count, int Right);

    private readonly (Vector3 Min, Vector3 Max, T Item)[] _items;
    private readonly List<Node> _nodes = [];

    public BoxTree(IEnumerable<(Vector3 Min, Vector3 Max, T Item)> items)
    {
        _items = items.ToArray();
        if (_items.Length > 0) Build(0, _items.Length);
    }

    /// <summary>Boxes tested since it was built.</summary>
    public int Checked { get; private set; }

    /// <summary>A node's left child comes right after it. A leaf has a count.</summary>
    private int Build(int first, int count)
    {
        Vector3 min = _items[first].Min, max = _items[first].Max;
        for (int i = first + 1; i < first + count; i++) (min, max) = (Vector3.Min(min, _items[i].Min), Vector3.Max(max, _items[i].Max));
        int at = _nodes.Count;
        _nodes.Add(new Node(min, max, first, count, 0));
        if (count <= LeafSize) return at;
        Vector3 size = max - min;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        Array.Sort(_items, first, count, Comparer<(Vector3 Min, Vector3 Max, T Item)>.Create((a, b) => (a.Min[axis] + a.Max[axis]).CompareTo(b.Min[axis] + b.Max[axis])));
        int half = count / 2;
        Build(first, half);
        int right = Build(first + half, count - half);
        _nodes[at] = new Node(min, max, first, 0, right);
        return at;
    }

    /// <summary>
    /// Follows a ray through the tree. <paramref name="hit"/> gets each thing whose box it crosses, and returns how far the
    /// ray still goes: a hit makes it shorter.
    /// </summary>
    public void Cast(Vector3 origin, Vector3 direction, float distance, Func<T, float, float> hit)
    {
        if (_nodes.Count == 0) return;
        Span<int> stack = stackalloc int[64];
        int depth = 0;
        stack[depth++] = 0;
        while (depth > 0)
        {
            int at = stack[--depth];
            var node = _nodes[at];
            Checked++;
            if (!Crosses(node.Min, node.Max, origin, direction, distance)) continue;
            if (node.Count == 0)
            {
                stack[depth++] = node.Right;
                stack[depth++] = at + 1;
                continue;
            }
            for (int i = node.First; i < node.First + node.Count; i++)
                if (Crosses(_items[i].Min, _items[i].Max, origin, direction, distance)) distance = MathF.Min(distance, hit(_items[i].Item, distance));
        }
    }

    private static bool Crosses(Vector3 min, Vector3 max, Vector3 origin, Vector3 direction, float distance)
    {
        float near = 0f, far = distance;
        for (int axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(direction[axis]) < 1e-12f)
            {
                if (origin[axis] < min[axis] || origin[axis] > max[axis]) return false;
                continue;
            }
            float a = (min[axis] - origin[axis]) / direction[axis], b = (max[axis] - origin[axis]) / direction[axis];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            if (near > far) return false;
        }
        return true;
    }
}

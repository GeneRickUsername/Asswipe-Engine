using System.Numerics;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Distances to a triangle mesh, less than zero inside it. Which side a point is on comes from the winding number, so small
/// holes and triangles that cross each other do no harm.
/// </summary>
public sealed class PartSurface
{
    private const int LeafSize = 4;
    /// <summary>A box this many times its size away counts as one point for the winding number.</summary>
    private const float Far = 2.5f;

    private struct Node
    {
        public Vector3 Low, High, Middle, Facing;
        public int First, Count, Right;
        public float Radius;
    }

    private readonly Vector3[] _points;
    private readonly int[] _corners;
    private readonly int[] _order;
    private readonly List<Node> _nodes = new();

    public PartSurface(IReadOnlyList<Vector3> points, IReadOnlyList<int> corners)
    {
        (_points, _corners) = (points.ToArray(), corners.ToArray());
        _order = Enumerable.Range(0, _corners.Length / 3).ToArray();
        if (_order.Length > 0) Build(0, _order.Length);
    }

    private (Vector3 A, Vector3 B, Vector3 C) Triangle(int t) => (_points[_corners[t * 3]], _points[_corners[t * 3 + 1]], _points[_corners[t * 3 + 2]]);

    private int Build(int first, int count)
    {
        var node = new Node { First = first, Count = count, Low = new Vector3(float.MaxValue), High = new Vector3(float.MinValue) };
        float area = 0f;
        for (int i = first; i < first + count; i++)
        {
            var (a, b, c) = Triangle(_order[i]);
            node.Low = Vector3.Min(node.Low, Vector3.Min(a, Vector3.Min(b, c)));
            node.High = Vector3.Max(node.High, Vector3.Max(a, Vector3.Max(b, c)));
            var facing = Vector3.Cross(b - a, c - a) * 0.5f;
            float size = facing.Length();
            node.Facing += facing;
            node.Middle += (a + b + c) / 3f * size;
            area += size;
        }
        node.Middle = area > 0f ? node.Middle / area : (node.Low + node.High) * 0.5f;
        node.Radius = Vector3.Max(node.High - node.Middle, node.Middle - node.Low).Length();
        int at = _nodes.Count;
        _nodes.Add(node);
        if (count <= LeafSize) return at;

        var span = node.High - node.Low;
        int axis = span.X > span.Y ? span.X > span.Z ? 0 : 2 : span.Y > span.Z ? 1 : 2;
        Array.Sort(_order, first, count, Comparer<int>.Create((s, t) => Along(s, axis).CompareTo(Along(t, axis))));
        int half = count / 2;
        Build(first, half);
        node.Right = Build(first + half, count - half);
        node.Count = 0;
        _nodes[at] = node;
        return at;
    }

    private float Along(int t, int axis)
    {
        var (a, b, c) = Triangle(t);
        return a[axis] + b[axis] + c[axis];
    }

    /// <summary>The nearest point of the mesh, its triangle, and its share of each corner of that.</summary>
    public (Vector3 Point, int Triangle, Vector3 Shares) Nearest(Vector3 from)
    {
        (float best, Vector3 point, int triangle, Vector3 shares) = (float.MaxValue, default, -1, default);
        Look(0);
        return (point, triangle, shares);

        void Look(int at)
        {
            var node = _nodes[at];
            if (node.Count > 0)
            {
                for (int i = node.First; i < node.First + node.Count; i++)
                {
                    var (a, b, c) = Triangle(_order[i]);
                    var on = NearestShares(from, a, b, c);
                    var p = a * on.X + b * on.Y + c * on.Z;
                    float d = Vector3.DistanceSquared(p, from);
                    if (d < best) (best, point, triangle, shares) = (d, p, _order[i], on);
                }
                return;
            }
            float left = Box(at + 1), right = Box(node.Right);
            (int near, float nearAt, int far, float farAt) = left < right ? (at + 1, left, node.Right, right) : (node.Right, right, at + 1, left);
            if (nearAt < best) Look(near);
            if (farAt < best) Look(far);
        }

        float Box(int at) => Vector3.DistanceSquared(from, Vector3.Clamp(from, _nodes[at].Low, _nodes[at].High));
    }

    public bool Holds(Vector3 point) => MathF.Abs(Winding(0, point)) > 0.5f;

    private float Winding(int at, Vector3 from)
    {
        var node = _nodes[at];
        var way = node.Middle - from;
        float distance = way.Length();
        if (distance > node.Radius * Far) return Vector3.Dot(way, node.Facing) / (4f * MathF.PI * distance * distance * distance);
        if (node.Count == 0) return Winding(at + 1, from) + Winding(node.Right, from);

        float sum = 0f;
        for (int i = node.First; i < node.First + node.Count; i++)
        {
            var (a, b, c) = Triangle(_order[i]);
            (a, b, c) = (a - from, b - from, c - from);
            float la = a.Length(), lb = b.Length(), lc = c.Length();
            sum += 2f * MathF.Atan2(Vector3.Dot(a, Vector3.Cross(b, c)), la * lb * lc + Vector3.Dot(a, b) * lc + Vector3.Dot(b, c) * la + Vector3.Dot(c, a) * lb);
        }
        return sum / (4f * MathF.PI);
    }

    /// <summary>The distance, and the way out of the mesh.</summary>
    public (float Distance, Vector3 Out) Distance(Vector3 from)
    {
        var (point, triangle, _) = Nearest(from);
        var way = from - point;
        float length = way.Length();
        if (length < 1e-5f)
        {
            var (a, b, c) = Triangle(triangle);
            var facing = Vector3.Cross(b - a, c - a);
            return (0f, facing.LengthSquared() > 0f ? Vector3.Normalize(facing) : Vector3.UnitY);
        }
        return Holds(from) ? (-length, -way / length) : (length, way / length);
    }

    /// <summary>What share of each corner makes the point of a triangle that is nearest to <paramref name="p"/>.</summary>
    private static Vector3 NearestShares(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return Vector3.UnitX;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return Vector3.UnitY;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return new Vector3(1f - d1 / (d1 - d3), d1 / (d1 - d3), 0f);
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return Vector3.UnitZ;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return new Vector3(1f - d2 / (d2 - d6), 0f, d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
        {
            float w = (d4 - d3) / (d4 - d3 + (d5 - d6));
            return new Vector3(0f, 1f - w, w);
        }
        float sum = va + vb + vc;
        return sum <= 0f ? Vector3.UnitX : new Vector3(va, vb, vc) / sum;
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>The triangles of a model, for what flies into it.</summary>
public sealed class HardShape
{
    private readonly Vector3[] _corners;
    private readonly Vector3 _middle;
    private readonly float _reach;

    public Vector3 Low { get; }
    public Vector3 High { get; }

    public HardShape(MeshData mesh, Vector3 offset) : this(mesh.Indices.Select(i => mesh.Vertices[i].Position + offset)) { }

    /// <param name="corners">Three for each triangle.</param>
    public HardShape(IEnumerable<Vector3> corners)
    {
        _corners = corners.ToArray();
        if (_corners.Length == 0) return;
        Vector3 low = _corners[0], high = low;
        foreach (var c in _corners) (low, high) = (Vector3.Min(low, c), Vector3.Max(high, c));
        (Low, High) = (low, high);
        _middle = (low + high) * 0.5f;
        _reach = _corners.Max(c => Vector3.Distance(c, _middle));
    }

    /// <summary>The first triangle that a line enters. The line and the answer are in the space of the model, and the distance counts in lengths of <paramref name="along"/>.</summary>
    public bool Hit(Vector3 from, Vector3 along, out float distance, out Vector3 normal)
    {
        (distance, normal) = (float.MaxValue, default);
        float length = along.LengthSquared();
        if (_corners.Length == 0 || length < 1e-12f) return false;
        float nearest = Vector3.Dot(_middle - from, along) / length;
        if (Vector3.Distance(from + along * nearest, _middle) > _reach) return false;
        for (int i = 0; i + 2 < _corners.Length; i += 3)
        {
            Vector3 a = _corners[i], ab = _corners[i + 1] - a, ac = _corners[i + 2] - a;
            var p = Vector3.Cross(along, ac);
            float det = Vector3.Dot(ab, p);
            if (MathF.Abs(det) < 1e-12f) continue;
            var to = from - a;
            float u = Vector3.Dot(to, p) / det;
            if (u is < 0f or > 1f) continue;
            var q = Vector3.Cross(to, ab);
            float v = Vector3.Dot(along, q) / det;
            if (v < 0f || u + v > 1f) continue;
            float t = Vector3.Dot(ac, q) / det;
            if (t < 0f || t >= distance) continue;
            (distance, normal) = (t, Vector3.Cross(ab, ac));
        }
        return distance < float.MaxValue;
    }
}

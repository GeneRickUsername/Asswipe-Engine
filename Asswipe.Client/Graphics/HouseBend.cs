using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Makes a straight house crooked, as its <see cref="HouseShape"/> says: moves every point of it, with its doors, glass and collision.
/// Below the eaves points only move sideways, so floors and steps stay level. Everything under the ground floor moves as the floor does.
/// </summary>
public sealed class HouseBend
{
    /// <summary>Edges longer than this (m) are cut in two, so that they can curve smoothly without micro-triangle overdraw.</summary>
    private const float LongestEdge = 1.6f, LongestSolidEdge = 2.0f;
    /// <summary>A box up to this high (m) lies level enough to stay a box.</summary>
    private const float LowBox = 0.5f;
    private const float EavesBlend = 0.4f;

    private readonly HouseShape _shape;
    private readonly float _floor, _eaves, _ridge, _halfWidth, _halfDepth, _topWidth, _topDepth, _roofWidth, _overhang;
    private readonly float _right, _forward, _twist, _phase;

    public HouseBend(HouseDesign fitted, int version, float floor, float eaves)
    {
        _shape = fitted.Shape;
        var (ground, top, roof) = (fitted.Floors[0], fitted.Floors[^1], fitted.Roof);
        (_floor, _eaves, _ridge) = (floor, eaves, roof.Lift + roof.Height);
        (_halfWidth, _halfDepth, _topWidth, _topDepth) = (ground.Width * 0.5f, ground.Depth * 0.5f, top.Width * 0.5f, top.Depth * 0.5f);
        (_roofWidth, _overhang) = (_topWidth + roof.Overhang, roof.Overhang);
        // Each version leans and turns another way. The first is as designed.
        float across = (version & 1) == 0 ? 1f : -1f, along = (version & 2) == 0 ? 1f : -1f, much = version == 0 ? 1f : 0.7f + 0.15f * (version % 3);
        const float radians = MathF.PI / 180f;
        _right = MathF.Tan(_shape.LeanRight * radians) * across * much;
        _forward = MathF.Tan(_shape.LeanForward * radians) * along * much;
        _twist = _shape.Twist * radians * across * along;
        _phase = _shape.Seed * 1.7f + version * 2.3f;
    }

    /// <summary>Where a point of the straight house is.</summary>
    public Vector3 Of(Vector3 p)
    {
        float over = MathF.Max(0f, p.Y - _floor), t = over / (_eaves - _floor), low = MathF.Min(t, 1f);
        float outward = _shape.Flare * (1f - low) * (1f - low) + _shape.Bulge * MathF.Sin(MathF.PI * low);
        float x = p.X + Math.Clamp(p.X / _halfWidth, -1f, 1f) * outward, z = p.Z + Math.Clamp(p.Z / _halfDepth, -1f, 1f) * outward;

        float wander = _shape.Wobble * MathF.Min(t, 1.6f);
        x += _right * over + wander * MathF.Sin(_phase + p.Z * 0.45f + p.Y * 0.6f);
        z += _forward * over + wander * MathF.Sin(_phase * 1.3f + 1.9f + p.X * 0.45f + p.Y * 0.5f);
        if (_twist != 0f)
        {
            var (sin, cos) = MathF.SinCos(_twist * MathF.Min(t, 1.6f));
            (x, z) = (x * cos + z * sin, z * cos - x * sin);
        }

        float y = p.Y;
        if (p.Y > _eaves)
        {
            float end = Math.Clamp(p.X / _roofWidth, -1f, 1f);
            y -= _shape.Sag * Math.Clamp((p.Y - _eaves) / _ridge, 0f, 1f) * (1f - end * end);
        }
        // Only what sticks out over the walls curls.
        float outside = MathF.Max(MathF.Abs(p.X) - _topWidth, MathF.Abs(p.Z) - _topDepth) / _overhang;
        if (_shape.Curl > 0f && outside > 0f && p.Y > _eaves - EavesBlend)
        {
            outside = MathF.Min(outside, 1f);
            y += _shape.Curl * outside * outside * MathF.Min(1f, (p.Y - _eaves + EavesBlend) / EavesBlend);
        }
        return new Vector3(x, y, z);
    }

    private Vector3 Normal(Vector3 p, Vector3 n)
    {
        const float h = 0.01f;
        // Two directions along the surface, moved with it.
        Vector3 a = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, n)), b = Vector3.Cross(n, a);
        var turned = Vector3.Cross(Of(p + a * h) - Of(p - a * h), Of(p + b * h) - Of(p - b * h));
        return turned.LengthSquared() > 1e-12f ? Vector3.Normalize(turned) : n;
    }

    /// <summary>Bends something that is built around <paramref name="at"/>, turned by <paramref name="turn"/>. It stays around that point.</summary>
    public SettlementMeshBuilder.Shape Bend(Vertex[] vertices, uint[] indices, Vector3 at, Quaternion turn)
    {
        var (points, triangles) = (vertices.ToList(), indices.ToList());
        Cut(points, LongestEdge, triangles);
        var (middle, back) = (Of(at), Quaternion.Conjugate(turn));
        for (int i = 0; i < points.Count; i++)
        {
            var v = points[i];
            Vector3 p = at + Vector3.Transform(v.Position, turn), n = Vector3.Transform(v.Normal, turn);
            (v.Position, v.Normal) = (Vector3.Transform(Of(p) - middle, back), Vector3.Transform(Normal(p, n), back));
            points[i] = v;
        }
        return new(points.ToArray(), triangles.ToArray());
    }

    /// <summary>Bends a house. Its doors and windows are bent on their own.</summary>
    public SettlementMeshBuilder.BuildingSpec Bend(SettlementMeshBuilder.BuildingSpec spec)
    {
        var (mesh, triangles) = Bend(spec.Vertices, spec.Indices, Vector3.Zero, Quaternion.Identity);

        var hard = spec.SolidVertices.Select(p => new Vertex { Position = p }).ToList();
        var hardTriangles = spec.SolidIndices.ToList();
        var boxes = new List<SettlementMeshBuilder.ColliderBox>();
        foreach (var box in spec.Colliders)
        {
            if (box.Size.Y <= LowBox || box.Center.Y + box.Size.Y * 0.5f <= _floor + 0.01f) boxes.Add(Moved(box));
            else AddBox(hard, hardTriangles, box);
        }
        Cut(hard, LongestSolidEdge, hardTriangles);
        // Only the points that are used: the solid parts are a small part of what is drawn.
        var used = new Dictionary<uint, uint>();
        var solid = new List<Vector3>();
        for (int i = 0; i < hardTriangles.Count; i++)
        {
            uint from = hardTriangles[i];
            if (!used.TryGetValue(from, out uint to))
            {
                used[from] = to = (uint)solid.Count;
                solid.Add(Of(hard[(int)from].Position));
            }
            hardTriangles[i] = to;
        }
        return spec with
        {
            Vertices = mesh, Indices = triangles, Colliders = boxes.ToArray(), SolidVertices = solid.ToArray(), SolidIndices = hardTriangles.ToArray(),
            Stairs = spec.Stairs.Select(s => new SettlementMeshBuilder.Staircase(Of(s.Foot), Of(s.Head))).ToArray()
        };
    }

    /// <summary>A level box where it is now, as wide as the floor around it has become.</summary>
    private SettlementMeshBuilder.ColliderBox Moved(SettlementMeshBuilder.ColliderBox box)
    {
        Vector3 half = box.Size * 0.5f, c = box.Center with { Y = box.Center.Y + half.Y };
        Vector3 x0 = Of(c - Vector3.UnitX * half.X), x1 = Of(c + Vector3.UnitX * half.X), z0 = Of(c - Vector3.UnitZ * half.Z), z1 = Of(c + Vector3.UnitZ * half.Z);
        var middle = (x0 + x1 + z0 + z1) * 0.25f;
        return new(middle with { Y = middle.Y - half.Y }, new Vector3(MathF.Max(0.02f, Level(x1 - x0)), box.Size.Y, MathF.Max(0.02f, Level(z1 - z0))), box.Yaw + MathF.Atan2(x0.Z - x1.Z, x1.X - x0.X));

        static float Level(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
    }

    private static void AddBox(List<Vertex> points, List<uint> triangles, SettlementMeshBuilder.ColliderBox box)
    {
        uint first = (uint)points.Count;
        for (int i = 0; i < 8; i++)
            points.Add(new Vertex { Position = box.Center + box.Size * 0.5f * new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1) });
        // Seen from outside, counterclockwise: front, back, right, left, top, bottom.
        foreach (var (a, b, c, d) in new (uint, uint, uint, uint)[] { (4, 5, 7, 6), (1, 0, 2, 3), (5, 1, 3, 7), (0, 4, 6, 2), (6, 7, 3, 2), (0, 1, 5, 4) })
            triangles.AddRange([first + a, first + b, first + c, first + a, first + c, first + d]);
    }

    /// <summary>Cuts triangles in two at their longest edge until no edge is longer than <paramref name="longest"/>. Neighbours are cut at the same points.</summary>
    private static void Cut(List<Vertex> points, float longest, List<uint> triangles)
    {
        var middles = new Dictionary<(uint, uint), uint>();
        var open = new Stack<(uint A, uint B, uint C)>();
        for (int i = triangles.Count - 3; i >= 0; i -= 3) open.Push((triangles[i], triangles[i + 1], triangles[i + 2]));
        triangles.Clear();
        float Long(uint a, uint b) => Vector3.DistanceSquared(points[(int)a].Position, points[(int)b].Position);
        while (open.TryPop(out var t))
        {
            float ab = Long(t.A, t.B), bc = Long(t.B, t.C), ca = Long(t.C, t.A), most = MathF.Max(ab, MathF.Max(bc, ca));
            if (most <= longest * longest) { triangles.AddRange([t.A, t.B, t.C]); continue; }
            var (a, b, c) = most == ab ? t : most == bc ? (t.B, t.C, t.A) : (t.C, t.A, t.B);
            var key = a < b ? (a, b) : (b, a);
            if (!middles.TryGetValue(key, out uint m))
            {
                middles[key] = m = (uint)points.Count;
                Vertex p = points[(int)a], q = points[(int)b];
                p.Position = (p.Position + q.Position) * 0.5f;
                p.Normal = p.Normal == q.Normal || p.Normal + q.Normal == Vector3.Zero ? p.Normal : Vector3.Normalize(p.Normal + q.Normal);
                p.UV = (p.UV + q.UV) * 0.5f;
                p.UV2 = (p.UV2 + q.UV2) * 0.5f;
                p.Color = (p.Color + q.Color) * 0.5f;
                points.Add(p);
            }
            open.Push((m, b, c));
            open.Push((a, m, c));
        }
    }
}

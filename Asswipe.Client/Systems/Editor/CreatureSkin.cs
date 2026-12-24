using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The skin of a creature in the pose it has now, for the Creature Editor: where a ray goes in and out, and what comes through it.</summary>
public sealed class CreatureSkin
{
    /// <summary>Directions to look for a way out of the body. They are no axes, so they seldom run along an edge.</summary>
    private static readonly Vector3[] Ways = [Vector3.Normalize(new(0.31f, 0.17f, 0.93f)), Vector3.Normalize(new(-0.83f, 0.23f, 0.51f)), Vector3.Normalize(new(0.57f, -0.13f, -0.81f))];

    private readonly List<Entity> _parts = new();
    private Vector3[] _points = [];
    private Vector3[] _unit = [];
    private uint[] _corners = [];
    private Vertex[] _source = [];
    private string[] _bones = [];
    private Vector3D<double> _origin;

    public bool Ready => _corners.Length > 0;

    /// <summary>Takes the skin as it is drawn now. False: it isn't there yet.</summary>
    public bool Take(Entity rig, VulkanMeshManager meshes)
    {
        (_points, _corners) = ([], []);
        if (!SkeletonHierarchy.IsAlive(rig)) return false;
        _parts.Clear();
        SkeletonHierarchy.CollectSubtree(rig, _parts, includeRoot: true, bonesOnly: false);
        foreach (var e in _parts)
        {
            if (!e.IsAlive() || !e.Has<RenderMeshComponent>() || !e.Has<TransformComponent>()) continue;
            var mesh = meshes.GetMesh(e.Get<RenderMeshComponent>().MeshId);
            if (mesh?.SkinSourceVertices is not { Length: > 0 } vertices || mesh.SkinSourceIndices is not { Length: >= 3 } indices) continue;

            // Until its bones have been worked out once, a new body isn't where it will stand.
            if (!e.Has<SkinnedMeshComponent>() || e.Get<SkinnedMeshComponent>() is not { PaletteValid: true, FinalBoneMatrices.Length: > 0 } skin) continue;

            _points = new Vector3[vertices.Length];
            SkinnedBlasCache.Skin(vertices, skin.FinalBoneMatrices, _points);
            var world = SkeletonHierarchy.ComputeWorldMatrix(e);
            _origin = world.GetTranslation();
            var turn = world.ToFloat() with { M41 = 0f, M42 = 0f, M43 = 0f };
            for (int i = 0; i < _points.Length; i++) _points[i] = Vector3.Transform(_points[i], turn);
            _corners = indices;
            (_source, _bones) = (vertices, mesh.SkeletonData?.BoneNames ?? []);
            _unit = new Vector3[_points.Length];
            return true;
        }
        return false;
    }

    /// <summary>Distances at which a ray goes through the skin, nearest first.</summary>
    public List<float> Crossings(Vector3D<double> from, Vector3 direction)
    {
        var found = new List<float>();
        var start = (from - _origin).ToFloat();
        for (int i = 0; i + 2 < _corners.Length; i += 3)
            if (Crosses(start, direction, _points[_corners[i]], _points[_corners[i + 1]], _points[_corners[i + 2]], out float at)) found.Add(at);
        found.Sort();
        return found;
    }

    /// <summary>The middle of the first stretch of body on a ray.</summary>
    public bool Middle(Vector3D<double> from, Vector3 direction, out Vector3D<double> point)
    {
        point = default;
        var through = Crossings(from, direction);
        if (through.Count < 2) return false;
        // Crossings nearer together than this are one fold of skin, or the shared edge of two triangles.
        const float fold = 0.005f;
        int way = through.FindIndex(t => t > through[0] + fold);
        if (way < 0) return false;
        point = from + (direction * ((through[0] + through[way]) * 0.5f)).ToDouble();
        return true;
    }

    /// <summary>The bone that the skin follows most where a ray first meets it, or null.</summary>
    public string? BoneAt(Vector3D<double> from, Vector3 direction)
    {
        var start = (from - _origin).ToFloat();
        (float nearest, int triangle) = (float.MaxValue, -1);
        for (int i = 0; i + 2 < _corners.Length; i += 3)
            if (Crosses(start, direction, _points[_corners[i]], _points[_corners[i + 1]], _points[_corners[i + 2]], out float at) && at < nearest) (nearest, triangle) = (at, i);
        if (triangle < 0) return null;

        uint most = MainBone(_source, _corners, triangle);
        return most < _bones.Length ? _bones[most] : null;
    }

    /// <summary>The bone that a triangle follows most.</summary>
    public static uint MainBone(Vertex[] vertices, uint[] corners, int triangle)
    {
        var shares = new Dictionary<uint, float>();
        for (int k = 0; k < 3; k++)
        {
            var v = vertices[corners[triangle + k]];
            for (int b = 0; b < 4; b++) shares[v.BoneIndices[b]] = shares.GetValueOrDefault(v.BoneIndices[b]) + v.BoneWeights[b];
        }
        return shares.MaxBy(s => s.Value).Key;
    }

    public bool Holds(Vector3D<double> point)
    {
        int inside = 0;
        foreach (var way in Ways) if (Crossings(point, way).Count % 2 == 1) inside++;
        return inside * 2 > Ways.Length;
    }

    /// <summary>About how far (m) an ellipsoid comes out of the skin. 0: the skin doesn't touch it.</summary>
    public float ComesOut(in ColliderPose pose, Vector3 halfExtents)
    {
        var toOrgan = Quaternion.Inverse(pose.Rotation);
        var center = (pose.Center - _origin).ToFloat();
        for (int i = 0; i < _points.Length; i++) _unit[i] = Vector3.Transform(_points[i] - center, toOrgan) / halfExtents;

        float nearest = 1f;
        var at = Vector3.Zero;
        for (int i = 0; i + 2 < _corners.Length; i += 3)
        {
            Vector3 a = _unit[_corners[i]], b = _unit[_corners[i + 1]], c = _unit[_corners[i + 2]];
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
            if (low.X > 1f || low.Y > 1f || low.Z > 1f || high.X < -1f || high.Y < -1f || high.Z < -1f) continue;
            var close = NearestToZero(a, b, c);
            float d = close.LengthSquared();
            if (d < nearest) (nearest, at) = (d, close);
        }
        return nearest < 1f ? OrganShape.Depth(at, halfExtents) : 0f;
    }

    public static bool Crosses(Vector3 from, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float at)
    {
        at = 0f;
        Vector3 ab = b - a, ac = c - a, p = Vector3.Cross(direction, ac);
        float det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        var s = (from - a) / det;
        float u = Vector3.Dot(s, p);
        if (u < 0f || u > 1f) return false;
        var q = Vector3.Cross(s, ab);
        float v = Vector3.Dot(direction, q);
        if (v < 0f || u + v > 1f) return false;
        at = Vector3.Dot(ac, q);
        return at > 0f;
    }

    /// <summary>The point of a triangle that is nearest to zero.</summary>
    public static Vector3 NearestToZero(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        float area = normal.LengthSquared();
        if (area > 1e-20f)
        {
            var on = normal * (Vector3.Dot(a, normal) / area);
            if (Vector3.Dot(Vector3.Cross(b - a, on - a), normal) >= 0f && Vector3.Dot(Vector3.Cross(c - b, on - b), normal) >= 0f && Vector3.Dot(Vector3.Cross(a - c, on - c), normal) >= 0f)
                return on;
        }
        Vector3 ab = Along(a, b), bc = Along(b, c), ca = Along(c, a), best = ab;
        if (bc.LengthSquared() < best.LengthSquared()) best = bc;
        return ca.LengthSquared() < best.LengthSquared() ? ca : best;
    }

    private static Vector3 Along(Vector3 a, Vector3 b)
    {
        var way = b - a;
        float length = way.LengthSquared();
        return length < 1e-20f ? a : a + way * Math.Clamp(-Vector3.Dot(a, way) / length, 0f, 1f);
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>Makes the skin and bones of a clay body part: balls along a spine, with a smooth skin around them.</summary>
public static class ClayMesh
{
    private readonly record struct Ring(Vector3 Middle, Vector3 Way, float Radius, float At, float Along);

    /// <param name="shape">The balls to use for the part's own.</param>
    public static MeshData Build(CreaturePartPrototype part, List<ClayBall>? shape = null)
    {
        var balls = shape is { Count: > 0 } ? shape : part.Balls;
        if (balls.Count < 2) throw new InvalidOperationException($"The clay part '{part.ID}' needs two balls or more.");
        int sides = Math.Max(part.Sides, 6);
        var rings = Rings(balls, sides, part.Open);

        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(rings[0].Way.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX, rings[0].Way));
        float around = MathF.Tau * rings.Max(r => r.Radius);
        for (int r = 0; r < rings.Count; r++)
        {
            var ring = rings[r];
            side = Vector3.Normalize(side - ring.Way * Vector3.Dot(side, ring.Way));
            var other = Vector3.Cross(ring.Way, side);
            // How fast it gets thicker here tips the normals.
            var (before, after) = (rings[Math.Max(r - 1, 0)], rings[Math.Min(r + 1, rings.Count - 1)]);
            float run = after.Along - before.Along, tip = after.Radius - before.Radius;
            var bones = BonesAt(ring.At, balls.Count);
            for (int i = 0; i <= sides; i++)
            {
                // The last point is the first again, on the other edge of the map.
                var (sin, cos) = MathF.SinCos(MathF.Tau * (i % sides) / sides);
                var outward = side * cos + other * sin;
                var slope = MathF.Sqrt(MathF.Max(0f, run * run - tip * tip));
                var uv = new Vector2(around * i / sides, ring.Along);
                vertices.Add(new Vertex
                {
                    Position = ring.Middle + outward * ring.Radius, Normal = Vector3.Normalize(outward * MathF.Max(slope, 1e-4f) - ring.Way * tip), Color = Vector4.One,
                    UV0 = uv, UV2 = uv, BoneIndices = bones.Bones, BoneWeights = bones.Weights,
                });
            }
            if (r == 0) continue;
            for (int i = 0; i < sides; i++)
            {
                uint a = (uint)((r - 1) * (sides + 1) + i), b = a + 1, c = a + (uint)sides + 1, d = c + 1;
                indices.AddRange([a, b, c, b, d, c]);
            }
        }
        return new MeshData(vertices.ToArray(), indices.ToArray(), Skeleton(balls));
    }

    private static List<Ring> Rings(List<ClayBall> balls, int sides, bool open)
    {
        var rings = new List<Ring>();
        float step = MathF.Tau * balls.Average(b => b.Radius) / sides;
        int last = balls.Count - 1;
        for (int i = 0; i < last; i++)
        {
            int steps = Math.Max(2, (int)MathF.Ceiling(Vector3.Distance(balls[i].At, balls[i + 1].At) / step));
            for (int k = i == 0 ? 0 : 1; k <= steps; k++) rings.Add(On(i, (float)k / steps));
        }
        // Half a ball over each end that isn't open.
        int cap = Math.Max(3, sides / 4);
        var (first, end) = (rings[0], rings[^1]);
        for (int k = 1; k <= cap; k++) rings.Add(Over(end, k, 1f));
        if (!open) for (int k = 1; k <= cap; k++) rings.Insert(0, Over(first, k, -1f));

        float along = 0f;
        for (int i = 0; i < rings.Count; i++)
        {
            if (i > 0) along += MathF.Sqrt(Vector3.DistanceSquared(rings[i].Middle, rings[i - 1].Middle) + MathF.Pow(rings[i].Radius - rings[i - 1].Radius, 2f));
            rings[i] = rings[i] with { Along = along };
        }
        return rings;

        Ring Over(Ring edge, int k, float way)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * k / cap);
            return edge with { Middle = edge.Middle + edge.Way * (edge.Radius * sin * way), Radius = k == cap ? 0f : edge.Radius * cos };
        }

        Ring On(int i, float t)
        {
            Vector3 a = balls[Math.Max(i - 1, 0)].At, b = balls[i].At, c = balls[i + 1].At, d = balls[Math.Min(i + 2, last)].At;
            if (i == 0) a = b * 2f - c;
            if (i + 1 == last) d = c * 2f - b;
            Vector3 start = (c - a) * 0.5f, stop = (d - b) * 0.5f;
            float t2 = t * t, t3 = t2 * t;
            var middle = b * (2f * t3 - 3f * t2 + 1f) + start * (t3 - 2f * t2 + t) + c * (3f * t2 - 2f * t3) + stop * (t3 - t2);
            var way = b * (6f * t2 - 6f * t) + start * (3f * t2 - 4f * t + 1f) + c * (6f * t - 6f * t2) + stop * (3f * t2 - 2f * t);
            float soft = t2 * (3f - 2f * t);
            return new Ring(middle, Vector3.Normalize(way), balls[i].Radius + (balls[i + 1].Radius - balls[i].Radius) * soft, i + t, 0f);
        }
    }

    /// <summary>Each bone has the skin up to the next ball, and shares what is around a ball with the one before.</summary>
    private static BoneShares BonesAt(float at, int balls)
    {
        int nearest = Math.Clamp((int)MathF.Round(at), 0, balls - 1);
        const float shared = 0.3f;
        float after = Math.Clamp(0.5f + (at - nearest) / (2f * shared), 0f, 1f);
        return nearest == 0 ? new BoneShares(default, Vector4.UnitX)
            : new BoneShares(new Vector4D<uint>((uint)nearest, (uint)nearest - 1, 0, 0), new Vector4(after, 1f - after, 0f, 0f));
    }

    private static AssimpSkeletonData Skeleton(List<ClayBall> balls)
    {
        var skeleton = new AssimpSkeletonData { BoneCount = (uint)balls.Count, BoneNames = balls.Select(b => b.Bone).ToArray(), RootNode = new AssimpNodeData { Name = "Clay", Transformation = Matrix4x4.Identity } };
        var (parent, above) = (skeleton.RootNode, Matrix4x4.Identity);
        for (int i = 0; i < balls.Count; i++)
        {
            // A bone points along its +Y at the next one.
            var way = i + 1 < balls.Count ? balls[i + 1].At - balls[i].At : balls[i].At - balls[i - 1].At;
            var bone = Matrix4x4.CreateFromQuaternion(global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, Vector3.Normalize(way))) * Matrix4x4.CreateTranslation(balls[i].At);
            Matrix4x4.Invert(bone, out var inverse);
            Matrix4x4.Invert(above, out var toParent);
            if (!skeleton.BoneInfo.TryAdd(balls[i].Bone, ((uint)i, inverse))) throw new InvalidOperationException($"Two clay balls are called '{balls[i].Bone}'.");
            var node = new AssimpNodeData { Name = balls[i].Bone, Transformation = bone * toParent };
            parent.Children.Add(node);
            (parent, above) = (node, bone);
        }
        return skeleton;
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>Finds the capsule along a bone that is nearest to the skin that follows it, for hits and ragdolls.</summary>
public static class HitShapeFit
{
    /// <summary>A bone with less skin than this (m²) gets no shape.</summary>
    private const float LeastSkin = 1e-4f;
    /// <summary>Tried ends of the capsule, in radii from the ends of the skin: a rounded end is a whole one in.</summary>
    private static readonly float[] Ends = [0f, 0.25f, 0.5f, 0.75f, 1f];

    private readonly record struct Patch(Vector3 At, float Area);

    /// <summary>For each bone its shape, or null. Places and sizes are in the bone's turn, in metres.</summary>
    public static BoneColliderDefinition?[] Of(MeshData mesh)
    {
        var skeleton = mesh.Skeleton!;
        var patches = new List<Patch>[skeleton.BoneNames.Length];
        for (int i = 0; i < patches.Length; i++) patches[i] = new List<Patch>();
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            Vector3 a = mesh.Vertices[mesh.Indices[i]].Position, b = mesh.Vertices[mesh.Indices[i + 1]].Position, c = mesh.Vertices[mesh.Indices[i + 2]].Position;
            patches[BoneShares.Main(mesh.Vertices, mesh.Indices, i)].Add(new Patch((a + b + c) / 3f, Vector3.Cross(b - a, c - a).Length() * 0.5f));
        }

        var shapes = new BoneColliderDefinition?[patches.Length];
        for (int i = 0; i < shapes.Length; i++)
        {
            if (patches[i].Sum(p => p.Area) < LeastSkin || !Matrix4x4.Invert(skeleton.BoneInfo[skeleton.BoneNames[i]].InvBindPose, out var bone) || !Matrix4x4.Decompose(bone, out _, out var turn, out var at)) continue;
            var back = Quaternion.Inverse(turn);
            shapes[i] = Fit(patches[i].Select(p => p with { At = Vector3.Transform(p.At - at, back) }).ToList());
            shapes[i]!.Bone = skeleton.BoneNames[i];
        }
        return shapes;
    }

    private static BoneColliderDefinition Fit(List<Patch> skin)
    {
        float area = skin.Sum(p => p.Area), low = skin.Min(p => p.At.Y), high = skin.Max(p => p.At.Y);
        var middle = skin.Aggregate(Vector3.Zero, (sum, p) => sum + p.At * (p.Area / area));
        float Across(Patch p) => new Vector2(p.At.X - middle.X, p.At.Z - middle.Z).Length();
        // Skin over an end is nearer to the bone than the rest, so the far half says how thick it is.
        float mean = skin.Sum(p => Across(p) * p.Area) / area;
        var side = skin.Where(p => Across(p) >= mean).ToList();
        float radius = side.Sum(p => Across(p) * p.Area) / side.Sum(p => p.Area);

        (float best, float from, float to) = (float.MaxValue, 0f, 0f);
        foreach (float start in Ends)
            foreach (float stop in Ends)
            {
                float a = low + start * radius, b = high - stop * radius;
                if (a > b) a = b = (a + b) * 0.5f;
                float off = skin.Sum(p => MathF.Abs(Vector3.Distance(p.At, new Vector3(middle.X, Math.Clamp(p.At.Y, a, b), middle.Z)) - radius) * p.Area);
                if (off < best) (best, from, to) = (off, a, b);
            }
        return new BoneColliderDefinition { Shape = ColliderShapeKind.Capsule, Radius = radius, Length = to - from, Offset = new Vector3(middle.X, (from + to) * 0.5f, middle.Z) };
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the body part editor draws of a part, in the part's own space: the ring at its root and the line of its bones.</summary>
public sealed record PartShape(float Radius, Vector3[] Bones)
{
    public static PartShape Of(MeshData part)
    {
        var skin = PartSkin.From(part.Vertices, part.Indices, 0);
        static float Across(Vector3 p) => new Vector2(p.X, p.Z).Length();
        // A part that is closed has no ring: it is as wide as the skin beside its root.
        var ring = skin.Rings().SelectMany(r => r).Select(i => skin.Points[i]).ToList();
        if (ring.Count == 0) ring = skin.Points.OrderBy(p => MathF.Abs(p.Y)).Take(12).ToList();
        var bones = new List<Vector3>();
        if (part.Skeleton is { } skeleton)
            foreach (string name in skeleton.BoneNames)
                if (Matrix4x4.Invert(skeleton.BoneInfo[name].InvBindPose, out var at)) bones.Add(at.Translation);
        return new PartShape(ring.Count == 0 ? 0f : ring.Max(Across), bones.ToArray());
    }
}

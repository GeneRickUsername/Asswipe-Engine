using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A creature as it came out of its parts once, in its own space.</summary>
/// <param name="Owners">For each bone, the joint it came with. Null: the body.</param>
/// <param name="Problems">Why a joint is not in it.</param>
public sealed record CreatureBuild(MeshData Mesh, CreatureJoint?[] Owners, IReadOnlyDictionary<CreatureJoint, string> Problems)
{
    /// <summary>The bones of the body, from the first to the last.</summary>
    public string[] Spine { get; } = Mesh.Skeleton!.BoneNames.Where((_, i) => i < Owners.Length && Owners[i] == null).ToArray();

    /// <summary>Where a bone is, or null when there is no such bone.</summary>
    public Matrix4x4? BoneAt(string bone) =>
        Mesh.Skeleton!.BoneInfo.TryGetValue(bone, out var info) && Matrix4x4.Invert(info.InvBindPose, out var at) ? at : null;

    /// <summary>The skin that a ray meets first: where, which way is out, and the bone it follows most.</summary>
    public bool Hit(Vector3 from, Vector3 direction, out Vector3 at, out Vector3 outward, out int bone)
    {
        (at, outward, bone) = (default, default, -1);
        (float nearest, int triangle) = (float.MaxValue, -1);
        var (vertices, corners) = (Mesh.Vertices, Mesh.Indices);
        for (int i = 0; i < corners.Length; i += 3)
            if (CreatureSkin.Crosses(from, direction, vertices[corners[i]].Position, vertices[corners[i + 1]].Position, vertices[corners[i + 2]].Position, out float t) && t < nearest) (nearest, triangle) = (t, i);
        if (triangle < 0) return false;

        at = from + direction * nearest;
        for (int k = 0; k < 3; k++) outward += vertices[corners[triangle + k]].Normal;
        outward = Vector3.Normalize(outward);
        bone = (int)BoneShares.Main(vertices, corners, triangle);
        return bone < Owners.Length;
    }
}

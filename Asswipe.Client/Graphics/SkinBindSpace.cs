using System.Numerics;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Puts a skinned mesh's bind pose into the same space as its skeleton.
///
/// Assimp documents a bone's offset matrix as "mesh space -> bone space", but some importers (FBX among them) produce
/// offsets that expect <em>scene</em>-space positions, i.e. they leave out the transform of the node that holds the mesh.
/// For character.fbx that node scales by 33.3 and rotates -90° about X, so raw vertices were skinned about pivots in the
/// wrong space and units: the bind pose looked fine, but any bone rotation swung vertices around a point far away, and
/// bone world positions (what IK targets are measured against) did not line up with the rendered mesh.
///
/// <see cref="Bake"/> decides which convention the file uses (by checking where each bone's most-weighted vertex lands
/// in that bone's space under both readings), then:
/// <list type="bullet">
/// <item>transforms vertices and normals once by <c>S = meshNodeGlobal * inverse(rootLocal)</c>, so the static mesh, the
/// shadow pass and the ray-tracing BLAS all see the bind pose where the skeleton is;</item>
/// <item>rewrites each inverse bind matrix to <c>inverse(S) * offsetMeshSpace</c>, so the skinning palette is identity in
/// bind pose and deforms around the right pivots.</item>
/// </list>
/// All matrices use System.Numerics row-vector order.
/// </summary>
public static class SkinBindSpace
{
    public enum OffsetConvention { MeshSpace, SceneSpace }

    public static OffsetConvention Bake(
        Span<Vertex> vertices,
        Matrix4x4 meshNodeGlobal,
        Matrix4x4 rootLocal,
        Matrix4x4[] offsets) // per palette slot, rewritten in place
    {
        OffsetConvention convention = DetectConvention(vertices, meshNodeGlobal, offsets);

        if (!Matrix4x4.Invert(rootLocal, out Matrix4x4 invRoot)) invRoot = Matrix4x4.Identity;
        Matrix4x4 s = meshNodeGlobal * invRoot;
        if (!Matrix4x4.Invert(s, out Matrix4x4 invS))
            return convention; // degenerate node transform: leave the data as imported

        // Normals use the inverse-transpose of S's linear part (row-vector form: transpose(inverse(S))).
        Matrix4x4 normalMatrix = Matrix4x4.Transpose(invS);

        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i].Position = Vector3.Transform(vertices[i].Position, s);
            Vector3 n = Vector3.TransformNormal(vertices[i].Normal, normalMatrix);
            vertices[i].Normal = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : vertices[i].Normal;
        }

        for (int b = 0; b < offsets.Length; b++)
        {
            Matrix4x4 meshSpaceOffset = convention == OffsetConvention.SceneSpace ? meshNodeGlobal * offsets[b] : offsets[b];
            offsets[b] = invS * meshSpaceOffset;
        }

        return convention;
    }

    /// <summary>
    /// For each bone, its most-weighted vertex should sit near the bone (small bone-space coordinates). Compares the
    /// median bone-space distance with the raw positions taken as mesh space vs. as needing the mesh node's transform.
    /// </summary>
    public static OffsetConvention DetectConvention(ReadOnlySpan<Vertex> vertices, Matrix4x4 meshNodeGlobal, Matrix4x4[] offsets)
    {
        if (meshNodeGlobal.IsIdentity || offsets.Length == 0) return OffsetConvention.MeshSpace;

        var bestWeight = new float[offsets.Length];
        var bestVertex = new int[offsets.Length];
        Array.Fill(bestVertex, -1);

        for (int v = 0; v < vertices.Length; v++)
        {
            var idx = vertices[v].BoneIndices;
            var w = vertices[v].BoneWeights;
            Consider(idx.X, w.X, v); Consider(idx.Y, w.Y, v); Consider(idx.Z, w.Z, v); Consider(idx.W, w.W, v);
        }

        var asMesh = new List<float>();
        var asScene = new List<float>();
        for (int b = 0; b < offsets.Length; b++)
        {
            if (bestVertex[b] < 0) continue;
            Vector3 p = vertices[bestVertex[b]].Position;
            asMesh.Add(Vector3.Transform(p, offsets[b]).Length());
            asScene.Add(Vector3.Transform(Vector3.Transform(p, meshNodeGlobal), offsets[b]).Length());
        }

        if (asMesh.Count == 0) return OffsetConvention.MeshSpace;
        asMesh.Sort();
        asScene.Sort();
        return asScene[asScene.Count / 2] < asMesh[asMesh.Count / 2] ? OffsetConvention.SceneSpace : OffsetConvention.MeshSpace;

        void Consider(uint bone, float weight, int vertex)
        {
            if (weight > 0f && bone < (uint)bestWeight.Length && weight > bestWeight[bone])
            {
                bestWeight[bone] = weight;
                bestVertex[bone] = vertex;
            }
        }
    }
}

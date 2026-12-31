using System.Numerics;
using Silk.NET.Assimp;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Where an imported scene's nodes put its meshes. Blender's FBX export leaves the vertices as modelled (Z up, metres) and
/// writes the turn to Y up and the x100 to centimetres on the object's node, so a static mesh needs its node's transform.
/// </summary>
public static unsafe class SceneNodes
{
    /// <summary>Global (scene root to node, row-vector) transform of the first node that references the mesh; identity without one.</summary>
    public static Matrix4x4 GlobalOf(Scene* scene, uint meshIndex) =>
        Find(scene->MRootNode, meshIndex, Matrix4x4.Identity) ?? Matrix4x4.Identity;

    /// <summary>What normals are multiplied by when positions are multiplied by <paramref name="transform"/>.</summary>
    public static Matrix4x4 ForNormals(Matrix4x4 transform) =>
        Matrix4x4.Invert(transform, out var inverse) ? Matrix4x4.Transpose(inverse) : transform;

    private static Matrix4x4? Find(Node* node, uint meshIndex, Matrix4x4 parentGlobal)
    {
        if (node == null) return null;
        Matrix4x4 global = Matrix4x4.Transpose(node->MTransformation) * parentGlobal;
        for (uint i = 0; i < node->MNumMeshes; i++)
            if (node->MMeshes[i] == meshIndex) return global;
        for (uint i = 0; i < node->MNumChildren; i++)
            if (Find(node->MChildren[i], meshIndex, global) is { } found) return found;
        return null;
    }
}

using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Assimp;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Converts imported scenes to the engine's unit: 1.0 = 1 metre.
///
/// FBX stores lengths in centimetres scaled by the file's <c>UnitScaleFactor</c> (1 = cm, 100 = m), and Assimp keeps
/// them as-is, so a 2 m character arrived 200+ units tall and every prototype had to carry a 0.01 scale that then leaked
/// into child offsets, stride lengths and IK tolerances. Formats without the metadata (OBJ, glTF, which is metres
/// already) are left alone.
///
/// The conversion is a uniform scale <c>S</c> applied to the whole scene, i.e. every node transform, bind matrix and
/// vertex is conjugated by <c>S</c>: rotation and scale parts are unchanged and only translations (and vertex positions)
/// are multiplied by the factor. World matrices built from the converted locals are the old ones expressed in metres,
/// so skinning (<c>inverseBind * boneModel * globalInverse</c>) is unaffected apart from its units.
/// </summary>
public static class SceneUnits
{
    /// <summary>Metres per scene unit, from the FBX <c>UnitScaleFactor</c> metadata (centimetres per unit); 1 when absent.</summary>
    public static unsafe float MetresPerUnit(Scene* scene)
    {
        if (scene == null || scene->MMetaData == null) return 1f;

        Metadata* meta = scene->MMetaData;
        for (uint i = 0; i < meta->MNumProperties; i++)
        {
            if (meta->MKeys[i].AsString != "UnitScaleFactor") continue;

            MetadataEntry entry = meta->MValues[i];
            double cmPerUnit = entry.MType switch
            {
                MetadataType.Float => *(float*)entry.MData,
                MetadataType.Double => *(double*)entry.MData,
                MetadataType.Int32 => *(int*)entry.MData,
                _ => double.NaN
            };

            return double.IsFinite(cmPerUnit) && cmPerUnit > 0 ? (float)(cmPerUnit / 100.0) : 1f;
        }

        return 1f;
    }

    public static void ScaleVertices(Span<Vertex> vertices, float metresPerUnit)
    {
        if (metresPerUnit == 1f) return;
        for (int i = 0; i < vertices.Length; i++)
            vertices[i].Position *= metresPerUnit;
    }

    /// <summary>Scales translations of every node in the tree and of each inverse bind matrix (S^-1 * M * S).</summary>
    public static void ScaleSkeleton(AssimpSkeletonData skeleton, float metresPerUnit)
    {
        if (metresPerUnit == 1f) return;

        var stack = new Stack<AssimpNodeData>();
        stack.Push(skeleton.RootNode);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            node.Transformation = ScaleTranslation(node.Transformation, metresPerUnit);
            foreach (var child in node.Children) stack.Push(child);
        }

        foreach (var name in skeleton.BoneInfo.Keys.ToList())
        {
            var (index, invBind) = skeleton.BoneInfo[name];
            skeleton.BoneInfo[name] = (index, ScaleTranslation(invBind, metresPerUnit));
        }
    }

    private static Matrix4x4 ScaleTranslation(Matrix4x4 m, float s)
    {
        m.M41 *= s;
        m.M42 *= s;
        m.M43 *= s;
        return m;
    }
}

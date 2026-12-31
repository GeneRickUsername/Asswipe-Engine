using System.Numerics;
using System.Text;
using Silk.NET.Assimp;
using File = System.IO.File;

namespace Asswipe.Shared.Models;

/// <summary>What the editors ask about a model file without loading it for drawing. Answers are kept.</summary>
public static unsafe class ModelFile
{
    private static readonly Dictionary<string, bool> Skinned = new();
    private static readonly Dictionary<string, (Vector3 Min, Vector3 Max)?> Sizes = new();
    private static Assimp? _assimp;

    /// <summary>
    /// Whether the model has a skeleton. Only looks for the format's own word for one (a glTF's <c>skins</c>, an FBX's
    /// <c>LimbNode</c>), which is quick enough to ask of every model in a list. False when the file is missing or can't hold one.
    /// </summary>
    public static bool HasSkeleton(string path)
    {
        lock (Skinned)
        {
            if (Skinned.TryGetValue(path, out bool known)) return known;
            return Skinned[path] = File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".glb" => GlbHeader(path).IndexOf("\"skins\""u8) >= 0,
                ".gltf" => File.ReadAllText(path).Contains("\"skins\"", StringComparison.Ordinal),
                ".fbx" => File.ReadAllBytes(path).AsSpan().IndexOf("LimbNode"u8) >= 0,
                _ => false
            };
        }
    }

    /// <summary>The corners of the box around a model (m, in its own space), or null when it can't be read.</summary>
    public static (Vector3 Min, Vector3 Max)? Bounds(string path)
    {
        lock (Sizes)
        {
            if (!Sizes.TryGetValue(path, out var size)) Sizes[path] = size = File.Exists(path) ? Measure(path) : null;
            return size;
        }
    }

    /// <summary>The JSON part of a GLB, which comes first.</summary>
    private static ReadOnlySpan<byte> GlbHeader(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        if (reader.BaseStream.Length < 20) return default;
        reader.BaseStream.Position = 12;
        int length = reader.ReadInt32();
        reader.ReadInt32();
        return reader.ReadBytes(Math.Max(0, length));
    }

    private static (Vector3, Vector3)? Measure(string path)
    {
        _assimp ??= Assimp.GetApi();
        Scene* scene = _assimp.ImportFile(path, 0);
        if (scene == null) return null;
        try
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            if (scene->MRootNode != null) Grow(scene, scene->MRootNode, Matrix4x4.Identity, ref min, ref max);
            float metres = SceneScale.MetresPerUnit(scene);
            return min.X <= max.X ? (min * metres, max * metres) : null;
        }
        finally { _assimp.FreeScene(scene); }
    }

    private static void Grow(Scene* scene, Node* node, Matrix4x4 above, ref Vector3 min, ref Vector3 max)
    {
        Matrix4x4 global = Matrix4x4.Transpose(node->MTransformation) * above;
        for (uint m = 0; m < node->MNumMeshes; m++)
        {
            var mesh = scene->MMeshes[node->MMeshes[m]];
            for (uint v = 0; v < mesh->MNumVertices; v++)
            {
                var at = Vector3.Transform(mesh->MVertices[v], global);
                (min, max) = (Vector3.Min(min, at), Vector3.Max(max, at));
            }
        }
        for (uint i = 0; i < node->MNumChildren; i++) Grow(scene, node->MChildren[i], global, ref min, ref max);
    }
}

using System.Numerics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Models;
using Silk.NET.Assimp;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The panel sockets in a model file: its empties whose name starts with <c>PanelSocket</c> (<c>PanelSocket_Left</c>,
/// <c>PanelSocket.001</c>). In Blender an empty that isn't turned faces the front (-Y) with its top up (Z), and its origin is the
/// middle of the panel's back. The server reads them too, so this needs no graphics. OBJ files can't hold empties.
/// </summary>
public static unsafe class ModelPanelSockets
{
    private const string Prefix = "panelsocket";
    /// <summary>In the names of nodes that the FBX importer adds for the parts of another node's transform.</summary>
    private const string ImporterNode = "$AssimpFbx$";

    private static readonly Dictionary<string, PanelSocket[]> Known = new();
    private static Assimp? _assimp;

    /// <summary>Those of a model, by name; none if it can't be read.</summary>
    public static IReadOnlyList<PanelSocket> Of(string path)
    {
        lock (Known)
        {
            if (!Known.TryGetValue(path, out var sockets)) Known[path] = sockets = System.IO.File.Exists(path) ? Read(path) : [];
            return sockets;
        }
    }

    private static PanelSocket[] Read(string path)
    {
        _assimp ??= Assimp.GetApi();
        Scene* scene = _assimp.ImportFile(path, 0);
        if (scene == null) return [];
        try
        {
            if (scene->MRootNode == null) return [];
            // Blender turns an object's own axes for glTF (Y up), but leaves them as they are for FBX (Z up).
            bool turned = !path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
            var found = new List<PanelSocket>();
            Look(scene->MRootNode, Matrix4x4.Identity, SceneScale.MetresPerUnit(scene), turned ? Vector3.UnitZ : -Vector3.UnitY, turned ? Vector3.UnitY : Vector3.UnitZ, found);
            return found.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray();
        }
        finally { _assimp.FreeScene(scene); }
    }

    private static void Look(Node* node, Matrix4x4 above, float metres, Vector3 front, Vector3 top, List<PanelSocket> found)
    {
        Matrix4x4 global = Matrix4x4.Transpose(node->MTransformation) * above;
        string name = node->MName.AsString;
        if (!name.Contains(ImporterNode, StringComparison.Ordinal) && NameOf(name) is { } called)
        {
            var normal = Vector3.TransformNormal(front, global);
            var up = Vector3.TransformNormal(top, global);
            if (normal.LengthSquared() > 0f && up.LengthSquared() > 0f)
                found.Add(new PanelSocket { Name = called, Center = global.Translation * metres, Normal = Vector3.Normalize(normal), Up = Vector3.Normalize(up) });
        }
        for (uint i = 0; i < node->MNumChildren; i++) Look(node->MChildren[i], global, metres, front, top, found);
    }

    /// <summary>What a socket is called, from its node's name ("Panel Socket_Left" is "left"), or null for another node.</summary>
    public static string? NameOf(string node)
    {
        string plain = new(node.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return plain.StartsWith(Prefix, StringComparison.Ordinal) ? plain[Prefix.Length..] : null;
    }
}

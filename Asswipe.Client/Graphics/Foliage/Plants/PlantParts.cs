using Asswipe.Client.Managers;
using Asswipe.Shared.Nature;

namespace Asswipe.Client.Graphics.Foliage.Plants;

/// <summary>Leaf and petal models that anyone can put in <see cref="Folder"/>. See <see cref="PlantPiece.Fit"/> for how they have to stand.</summary>
public sealed class PlantParts(VulkanMeshManager meshes) : EngineClass
{
    public const string Folder = "Assets/Models/Nature/Parts";
    private const int MaxPartVertices = 512, MaxPartTriangles = 512;
    private static readonly string[] Kinds = [".glb", ".gltf", ".obj", ".fbx"];

    private readonly Dictionary<string, (PlantPiece Piece, string Stamp)> _pieces = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drops cached models so newly added or edited part files are picked up immediately.</summary>
    public void Reload() => _pieces.Clear();

    /// <summary>Every shape a leaf or petal can have: the painted ones and then the models.</summary>
    public static List<string> Shapes() =>
        [.. PlantPiece.LeafShapes, .. Files().Select(f => Path.GetFileNameWithoutExtension(f)!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static IEnumerable<string> Files()
    {
        string folder = Directory.Exists(Folder) ? Folder : Path.Combine(AppContext.BaseDirectory, Folder);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(f => Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())) : [];
    }

    private static string? FindFile(string shape) =>
        Files().FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), shape, StringComparison.OrdinalIgnoreCase));

    private static string FileStamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? $"{info.Name}:{info.Length}:{info.LastWriteTimeUtc.Ticks}" : string.Empty;
    }

    /// <summary>Content stamp of a custom part file for impostor cache invalidation.</summary>
    public string Stamp(string shape)
    {
        if (PlantPiece.IsPainted(shape)) return string.Empty;
        return FindFile(shape) is { } file ? FileStamp(file) : string.Empty;
    }

    /// <summary>The model of that name. Null for a painted shape, and for a model that is gone, broken, or too dense.</summary>
    public PlantPiece? Of(string shape)
    {
        if (PlantPiece.IsPainted(shape)) return null;
        string? file = FindFile(shape);
        if (file == null)
        {
            _pieces.Remove(shape);
            return null;
        }
        string stamp = FileStamp(file);
        if (_pieces.TryGetValue(shape, out var cached) && cached.Stamp == stamp) return cached.Piece;
        try
        {
            var model = meshes.ReadFile(file);
            int triCount = model.Indices.Length / 3;
            if (model.Vertices.Length > MaxPartVertices || triCount > MaxPartTriangles)
            {
                LogWarning($"The plant part '{shape}' has {model.Vertices.Length} vertices and {triCount} triangles (limit {MaxPartVertices} verts / {MaxPartTriangles} tris) and was skipped.");
                return null;
            }
            var piece = PlantPiece.Fit([.. model.Vertices.Select(v => v.Position)], [.. model.Indices.Select(i => (int)i)]);
            if (piece != null)
            {
                _pieces[shape] = (piece, stamp);
                return piece;
            }
        }
        catch (Exception ex) { LogWarning($"The plant part '{shape}' can't be read: {ex.Message}"); }
        return null;
    }
}

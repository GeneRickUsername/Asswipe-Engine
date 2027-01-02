using Asswipe.Client.Managers;
using Asswipe.Shared.Nature;

namespace Asswipe.Client.Graphics.Foliage.Plants;

/// <summary>Leaf and petal models that anyone can put in <see cref="Folder"/>. See <see cref="PlantPiece.Fit"/> for how they have to stand.</summary>
public sealed class PlantParts(VulkanMeshManager meshes) : EngineClass
{
    public const string Folder = "Assets/Models/Nature/Parts";
    private static readonly string[] Kinds = [".glb", ".gltf", ".obj", ".fbx"];

    private readonly Dictionary<string, PlantPiece?> _pieces = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every shape a leaf or petal can have: the painted ones and then the models.</summary>
    public static List<string> Shapes() =>
        [.. PlantPiece.LeafShapes, .. Files().Select(f => Path.GetFileNameWithoutExtension(f)!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static IEnumerable<string> Files()
    {
        string folder = Directory.Exists(Folder) ? Folder : Path.Combine(AppContext.BaseDirectory, Folder);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(f => Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())) : [];
    }

    /// <summary>The model of that name. Null for a painted shape, and for a model that is gone or broken.</summary>
    public PlantPiece? Of(string shape)
    {
        if (PlantPiece.IsPainted(shape)) return null;
        if (_pieces.TryGetValue(shape, out var piece)) return piece;
        try
        {
            if (Files().FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), shape, StringComparison.OrdinalIgnoreCase)) is { } file)
            {
                var model = meshes.ReadFile(file);
                piece = PlantPiece.Fit([.. model.Vertices.Select(v => v.Position)], [.. model.Indices.Select(i => (int)i)]);
            }
        }
        catch (Exception ex) { LogWarning($"The plant part '{shape}' can't be read: {ex.Message}"); }
        return _pieces[shape] = piece;
    }
}

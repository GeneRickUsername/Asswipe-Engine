using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Graphics.Foliage.Plants;

/// <summary>Turns a design of the Plant Editor into what <see cref="FoliageModelLoader"/> draws.</summary>
public static class PlantModel
{
    private const float StemRoughness = 0.88f, LeafRoughness = 0.8f;
    /// <summary>What a leaf looks like whose model is gone.</summary>
    private const string PlainLeaf = "Oval", PlainPetal = "Petal";
    /// <summary>Goes up when the same design grows or is painted another way, so that old flat pictures aren't used.</summary>
    private const int Version = 1;

    public static (GrownPlant Plant, List<FoliagePart> Parts) Build(PlantDesignPrototype design, FoliageSpeciesPrototype species, PlantParts parts)
    {
        var (leaf, petal) = (parts.Of(design.Leaf), parts.Of(design.Petal));
        string leafShape = leaf != null || PlantPiece.IsPainted(design.Leaf) ? design.Leaf : PlainLeaf;
        string petalShape = petal != null || PlantPiece.IsPainted(design.Petal) ? design.Petal : PlainPetal;
        var plant = PlantGrower.Grow(design, leaf, petal);

        var made = new List<FoliagePart>();
        Solid(plant.Stems, () => PlantPainter.Bark(design.Bark, design.StemColor));
        Solid(plant.Vines, () => PlantPainter.Bark(PlantBark.Smooth, design.VineColor));
        Solid(plant.Cores, () => (PlantPainter.Plain(design.CoreColor), null));
        Card(plant.Leaves, () => PlantPainter.Leaf(leafShape, design.LeafColor, design.LeafTipColor));
        Card(plant.Petals, () => PlantPainter.Leaf(petalShape, design.PetalColor, design.PetalTipColor));
        return (plant, made);

        void Solid(PlantMesh mesh, Func<(CpuRgbaImage, CpuRgbaImage?)> paint)
        {
            if (mesh.Indices.Count == 0) return;
            var (color, normal) = paint();
            made.Add(new FoliagePart(Vertices(mesh), [.. mesh.Indices], color, normal, false, false, species.BarkTint, StemRoughness));
        }

        void Card(PlantMesh mesh, Func<CpuRgbaImage> paint)
        {
            if (mesh.Indices.Count > 0) made.Add(new FoliagePart(Vertices(mesh), [.. mesh.Indices], paint(), null, true, true, species.LeafTint, LeafRoughness));
        }
    }

    /// <summary>Two designs that look different have different keys.</summary>
    public static string Key(PlantDesignPrototype design) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Version}|{PlantFiles.Text(design)}")))[..16].ToLowerInvariant();

    private static Vertex[] Vertices(PlantMesh mesh)
    {
        var made = new Vertex[mesh.Vertices.Count];
        for (int i = 0; i < made.Length; i++)
        {
            var v = mesh.Vertices[i];
            made[i] = new Vertex { Position = v.Position, Normal = v.Normal, UV = v.UV, UV2 = v.UV, Color = new Vector4(v.Wind, 1f) };
        }
        return made;
    }
}

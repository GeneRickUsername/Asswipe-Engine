using System.Numerics;

namespace Asswipe.Shared.Nature;

/// <summary>One hierarchical skeletal wind bone of a grown plant (Depth 0 = trunk, 1 = primary branch, 2 = twig, 3 = root).</summary>
public readonly record struct PlantWindBone(Vector3 Start, Vector3 End, Vector3 Pivot, float BranchFlex, float Phase, byte Depth);

/// <summary>A plant that <see cref="PlantGrower"/> grew. It stands on the origin and up is +Y.</summary>
public sealed class GrownPlant
{
    public readonly PlantMesh Stems = new(), Vines = new(), Leaves = new(), Petals = new(), Cores = new();
    public readonly List<PlantWindBone> Bones = new();
    public int StemCount, LeafCount, BloomCount;

    public IEnumerable<PlantMesh> Meshes => [Stems, Vines, Leaves, Petals, Cores];
    public int Triangles => Meshes.Sum(m => m.Indices.Count) / 3;

    public (Vector3 Low, Vector3 High) Bounds()
    {
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var mesh in Meshes)
            foreach (var v in mesh.Vertices) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
        return low.X > high.X ? (Vector3.Zero, Vector3.Zero) : (low, high);
    }

    /// <summary>Leaves deep inside the crown get less light.</summary>
    public void Shade(float darkest)
    {
        if (Leaves.Vertices.Count == 0) return;
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var v in Leaves.Vertices) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
        var (middle, half) = ((low + high) * 0.5f, Vector3.Max((high - low) * 0.5f, new Vector3(0.01f)));
        for (int i = 0; i < Leaves.Vertices.Count; i++)
        {
            var v = Leaves.Vertices[i];
            var from = (v.Position - middle) / half;
            float light = Math.Clamp(darkest + (1f - darkest) * (0.75f * from.Length() + 0.35f * from.Y), darkest, 1.05f);
            Leaves.Vertices[i] = v with { Wind = v.Wind with { Z = light } };
        }
    }
}

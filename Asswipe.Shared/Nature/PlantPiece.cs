using System.Numerics;

namespace Asswipe.Shared.Nature;

/// <summary>
/// A leaf or petal before it is put on a plant: one long and one wide, with its foot at the origin. Y goes along it, X across and Z
/// out of its upper side.
/// </summary>
public sealed record PlantPiece(Vector3[] Points, int[] Triangles)
{
    /// <summary>The shapes that are painted onto a plain piece. Everything else is a model.</summary>
    public static readonly string[] LeafShapes = ["Banana", "Frond", "Oval", "Hand", "Spray", "Petal"];

    /// <summary>A flat strip that the shape is cut out of by its texture.</summary>
    public static readonly PlantPiece Plain = Strip(7);
    /// <summary>The same with fewer triangles, for plants with hundreds of small leaves.</summary>
    public static readonly PlantPiece Small = Strip(4);

    public static bool IsPainted(string shape) => LeafShapes.Contains(shape);

    /// <summary>Makes a model of any size one long and one wide. It has to stand on its foot (+Y) and face +Z.</summary>
    public static PlantPiece? Fit(Vector3[] points, int[] triangles)
    {
        if (points.Length < 3 || triangles.Length < 3) return null;
        Vector3 low = points[0], high = points[0];
        foreach (var p in points) (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
        var size = high - low;
        if (size.X < 1e-5f || size.Y < 1e-5f) return null;
        float middle = (low.X + high.X) * 0.5f;
        return new PlantPiece([.. points.Select(p => new Vector3((p.X - middle) / size.X, (p.Y - low.Y) / size.Y, p.Z / size.X))], triangles);
    }

    private static PlantPiece Strip(int rows)
    {
        var points = new List<Vector3>();
        var triangles = new List<int>();
        for (int i = 0; i <= rows; i++)
            for (int k = -1; k <= 1; k++) points.Add(new Vector3(k * 0.5f, i / (float)rows, 0f));
        for (int i = 0; i < rows; i++)
            for (int k = 0; k < 2; k++)
            {
                int a = i * 3 + k;
                triangles.AddRange([a, a + 1, a + 4, a, a + 4, a + 3]);
            }
        return new PlantPiece([.. points], [.. triangles]);
    }
}

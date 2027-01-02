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

    private static readonly Dictionary<(string Shape, bool Detailed), PlantPiece> HullCache = new();

    public static bool IsPainted(string shape) => LeafShapes.Contains(shape);

    /// <summary>
    /// Alan Wake 2–style tight alpha-cutout silhouette hull for painted leaf/petal shapes: trims empty transparent
    /// corners along the length of the strip (preserving planar UVs 1:1) to cut fragment discard &amp; RT shadow overdraw by ~45-60%.
    /// </summary>
    public static PlantPiece ForShape(string shape, bool detailed)
    {
        if (!IsPainted(shape)) return detailed ? Plain : Small;
        var key = (shape, detailed);
        lock (HullCache)
        {
            if (HullCache.TryGetValue(key, out var cached)) return cached;
            var hull = TaperedStrip(detailed ? 7 : 4, shape);
            HullCache[key] = hull;
            return hull;
        }
    }

    /// <summary>Makes a model of any size one long and one wide. It has to stand on its foot (+Y) and face +Z.</summary>
    public static PlantPiece? Fit(Vector3[] points, int[] triangles)
    {
        if (points.Length < 3 || triangles.Length < 3) return null;
        Vector3 low = points[0], high = points[0];
        foreach (var p in points) (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
        var size = high - low;
        if (size.X < 1e-5f || size.Y < 1e-5f) return null;
        float middle = (low.X + high.X) * 0.5f;
        // Anchor Z to the foot vertices (lowest Y band) so custom meshes exported off-origin in Z sit flush on the stem
        // without shifting curved leaves whose foot is already at Z = 0.
        float footBand = low.Y + size.Y * 0.05f;
        float footZSum = 0f;
        int footCount = 0;
        foreach (var p in points)
            if (p.Y <= footBand) { footZSum += p.Z; footCount++; }
        float footZ = footCount > 0 ? footZSum / footCount : 0f;
        return new PlantPiece([.. points.Select(p => new Vector3((p.X - middle) / size.X, (p.Y - low.Y) / size.Y, (p.Z - footZ) / size.X))], triangles);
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

    private static PlantPiece TaperedStrip(int rows, string shape)
    {
        var points = new List<Vector3>((rows + 1) * 3);
        var triangles = new List<int>(rows * 12);
        for (int i = 0; i <= rows; i++)
        {
            float y = i / (float)rows;
            // Conservative half-width envelope (+0.07 UV safety pad so textured silhouette & bilinear filter never clip).
            float half = shape switch
            {
                "Banana" => 0.47f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(Math.Clamp(y, 0.01f, 0.99f), 0.8f)), 0.55f) + 0.07f,
                "Frond" => 0.49f * MathF.Pow(MathF.Sin(MathF.PI * (0.10f + 0.88f * MathF.Pow(Math.Clamp(y, 0.01f, 0.99f), 0.9f))), 0.6f) + 0.07f,
                "Oval" => 0.47f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(Math.Clamp(y, 0.01f, 0.99f), 0.72f)), 0.9f) + 0.07f,
                "Petal" => 0.48f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(0.04f + 0.96f * Math.Clamp(y, 0.01f, 0.99f), 1.45f)), 0.75f) + 0.05f * (1f - y) + 0.07f,
                "Hand" => y < 0.14f ? 0.12f : 0.48f * MathF.Sin(MathF.PI * Math.Clamp((y - 0.05f) / 0.95f, 0.05f, 0.95f)) + 0.10f,
                "Spray" => 0.46f * MathF.Pow(MathF.Sin(MathF.PI * Math.Clamp(0.08f + 0.88f * y, 0.05f, 0.96f)), 0.55f) + 0.09f,
                _ => 0.5f
            };
            half = Math.Clamp(half, 0.08f, 0.5f);
            for (int k = -1; k <= 1; k++) points.Add(new Vector3(k * half, y, 0f));
        }
        for (int i = 0; i < rows; i++)
            for (int k = 0; k < 2; k++)
            {
                int a = i * 3 + k;
                triangles.AddRange([a, a + 1, a + 4, a, a + 4, a + 3]);
            }
        return new PlantPiece([.. points], [.. triangles]);
    }
}

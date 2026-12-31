using System.Numerics;

namespace Asswipe.Shared.Data.Cars;

/// <summary>Something bolted onto a car, such as its seat: it hits things as the car's own corners do, and its bolts feel it.</summary>
public sealed class CarFixture
{
    private const float Apart = 0.5f;

    /// <summary>What of it can hit something, in the coordinates of the car's grid.</summary>
    public Vector3 Center, Size;
    public Quaternion Turn = Quaternion.Identity;
    public required IReadOnlyList<Vector3> Points { get; init; }
    /// <summary>What it was pushed with since the car last moved (Ns), in the axes of the grid.</summary>
    public Vector3 Pushed { get; set; }

    /// <summary>Points round a box, but not on its underside unless <paramref name="under"/>.</summary>
    public static List<Vector3> Round(Vector3 center, Vector3 size, bool under)
    {
        var points = new List<Vector3>();
        int nx = Along(size.X), ny = Along(size.Y), nz = Along(size.Z);
        for (int x = 0; x <= nx; x++)
        for (int y = under ? 0 : 1; y <= ny; y++)
        for (int z = 0; z <= nz; z++)
            if (x == 0 || x == nx || y == 0 || y == ny || z == 0 || z == nz) points.Add(center + size * (new Vector3((float)x / nx, (float)y / ny, (float)z / nz) - new Vector3(0.5f)));
        return points;
        static int Along(float length) => Math.Max(1, (int)MathF.Ceiling(length / Apart - 0.1f));
    }
}

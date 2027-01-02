using System.Numerics;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Cuts a grid of points where a number goes below 0, and adds what is left to a sheet, with clean edges round the holes.</summary>
public sealed class ClothLattice(ClothSheet sheet, Vector3[,] at, float[,] inside, Func<Vector3, int, int, SkinPoint> skin)
{
    private readonly Dictionary<(int, int), int> _kept = new();
    private readonly Dictionary<((int, int), (int, int)), int> _crossed = new();
    /// <summary>What was made of the last row.</summary>
    public readonly HashSet<int> Rim = new();

    private int Last => at.GetLength(1) - 1;

    public void Quad((int S, int R) a, (int S, int R) b, (int S, int R) c, (int S, int R) d)
    {
        Triangle(a, b, c);
        Triangle(a, c, d);
    }

    public void Triangle((int S, int R) a, (int S, int R) b, (int S, int R) c)
    {
        Span<(int S, int R)> corners = [a, b, c];
        Span<int> shape = stackalloc int[4];
        int count = 0;
        for (int k = 0; k < 3; k++)
        {
            var (p, q) = (corners[k], corners[(k + 1) % 3]);
            float ip = inside[p.S, p.R], iq = inside[q.S, q.R];
            if (ip >= 0f) shape[count++] = Keep(p);
            if (ip > 0f && iq < 0f || ip < 0f && iq > 0f) shape[count++] = Cross(p, q);
        }
        for (int k = 1; k + 1 < count; k++) sheet.Triangles.Add((shape[0], shape[k], shape[k + 1]));
    }

    private int Keep((int S, int R) p)
    {
        if (_kept.TryGetValue(p, out int known)) return known;
        int made = _kept[p] = sheet.Add(at[p.S, p.R], skin(at[p.S, p.R], p.S, p.R));
        if (p.R == Last) Rim.Add(made);
        return made;
    }

    private int Cross((int S, int R) p, (int S, int R) q)
    {
        if (inside[p.S, p.R] < 0f) (p, q) = (q, p);
        if (_crossed.TryGetValue((p, q), out int known)) return known;
        float t = inside[p.S, p.R] / (inside[p.S, p.R] - inside[q.S, q.R]);
        var place = Vector3.Lerp(at[p.S, p.R], at[q.S, q.R], t);
        int made = _crossed[(p, q)] = sheet.Add(place, skin(place, p.S, p.R));
        if (p.R == Last && q.R == Last) Rim.Add(made);
        return made;
    }
}

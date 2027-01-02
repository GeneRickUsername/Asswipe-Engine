using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>A piece of cloth or metal as points and triangles of its outside. It is given a thickness, an inside and edges when it is written.</summary>
public sealed class ClothSheet(ClothBody body, SoftPart part)
{
    public readonly List<Vector3> At = new();
    public readonly List<SkinPoint> Skin = new();
    public readonly List<(int A, int B, int C)> Triangles = new();
    private readonly List<float> _free = new();
    private readonly ClothWriter _write = new(body, part);

    public int Add(Vector3 at, in SkinPoint skin, float free = 0f)
    {
        At.Add(at);
        Skin.Add(skin with { At = at });
        _free.Add(MathF.Abs(free));
        return At.Count - 1;
    }

    /// <summary>A four-cornered piece, counterclockwise as seen from outside. Corners that are in one place are fine.</summary>
    public void Quad(int a, int b, int c, int d)
    {
        Face(a, b, c);
        Face(a, c, d);
    }

    private void Face(int a, int b, int c)
    {
        if (a != b && b != c && c != a && Vector3.Cross(At[b] - At[a], At[c] - At[a]).LengthSquared() > 1e-16f) Triangles.Add((a, b, c));
    }

    /// <summary>Writes what was added, and begins again.</summary>
    /// <param name="inside">If the inside can be seen.</param>
    /// <param name="deep">How thick it is at each point. Without it, as thick as the part.</param>
    /// <param name="down">Which way its back is, for something too small to go by its normals.</param>
    public void Close(bool inside = true, Func<int, float>? deep = null, Vector3? down = null)
    {
        var normals = ClothBody.Normals(At, Triangles);
        var edges = new HashSet<(int, int)>();
        foreach (var (a, b, c) in Triangles) { edges.Add((a, b)); edges.Add((b, c)); edges.Add((c, a)); }
        Vector3 Back(int i) => At[i] + (down ?? -normals[i]) * (deep?.Invoke(i) ?? part.Thickness);
        foreach (var (a, b, c) in Triangles)
        {
            _write.Triangle(Front(a), Front(b), Front(c));
            if (inside) _write.Triangle(Lining(a), Lining(c), Lining(b));
        }
        foreach (var (a, b) in edges)
        {
            if (edges.Contains((b, a))) continue;
            var away = Vector3.Cross(At[b] - At[a], normals[a] + normals[b]);
            if (away.LengthSquared() < 1e-16f) continue;
            away = Vector3.Normalize(away);
            _write.Triangle(new(At[b], away, Skin[b], _free[b]), new(At[a], away, Skin[a], _free[a]), new(Back(a), away, Skin[a], _free[a]));
            _write.Triangle(new(At[b], away, Skin[b], _free[b]), new(Back(a), away, Skin[a], _free[a]), new(Back(b), away, Skin[b], _free[b]));
        }
        At.Clear();
        Skin.Clear();
        Triangles.Clear();
        _free.Clear();

        ClothWriter.Corner Front(int i) => new(At[i], normals[i], Skin[i], _free[i]);
        // Less than 0 says that it is an inside.
        ClothWriter.Corner Lining(int i) => new(Back(i), -normals[i], Skin[i], -MathF.Max(_free[i], 1e-4f));
    }

    public MeshData Done() => _write.Done();
}

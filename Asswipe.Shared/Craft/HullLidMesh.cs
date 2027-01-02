using System.Numerics;
using Asswipe.Shared.Systems.Craft;

namespace Asswipe.Shared.Craft;

/// <summary>The shape of the lid of a stamp: as its opening is, with a raised middle and a handle on both sides. In the lid's own space, where it faces y and z is away from the hinge.</summary>
public static class HullLidMesh
{
    /// <summary>How large the raised middle is, as a share of the lid, how far it stands out (m), and how wide its slope is, as a share.</summary>
    private const float Middle = 0.78f, MiddleHigh = 0.012f, Slope = 0.05f;
    /// <summary>A handle (m), and where it is between the middle of the lid (0) and its edge (1).</summary>
    private const float HandleLong = 0.16f, HandleWide = 0.025f, HandleHigh = 0.045f, HandleAt = 0.6f;
    private const float Gap = 0.005f;
    private const int HandlePaint = 8; // brass

    public static CraftMeshData Build(in CraftLid lid, int slots)
    {
        var data = new CraftMeshData();
        var stamp = lid.Stamp;
        var turn = Quaternion.Inverse(CraftInteriorSystem.BuildFaceOrientation(lid.Normal, lid.Across));
        // A door has its hinge at the side, so the up of its opening is along the hinge.
        var right = Vector3.Transform(lid.IsDoor ? Vector3.Cross(lid.Across, lid.Normal) : -lid.Across, turn);
        var up = Vector3.Transform(lid.IsDoor ? lid.Across : Vector3.Cross(lid.Normal, -lid.Across), turn);
        var half = new Vector2(stamp.Width, stamp.Height) * 0.5f;
        var fit = new Vector2(MathF.Max(0.1f, 1f - Gap / half.X), MathF.Max(0.1f, 1f - Gap / half.Y));
        var around = stamp.Outline().Select(p => right * (p.X * fit.X) + up * (p.Y * fit.Y)).ToList();
        float thick = MathF.Max(0.02f, lid.ThicknessMm * 0.001f) * 0.5f;
        var paint = HullShellMesh.Uv1(stamp.Paint, slots);
        for (int side = -1; side <= 1; side += 2)
        {
            var outward = Vector3.UnitY * side;
            Ring(data, around, 1f, thick * side, Middle + Slope, thick * side, outward, paint);
            Ring(data, around, Middle + Slope, thick * side, Middle, (thick + MiddleHigh) * side, outward, paint);
            Ring(data, around, Middle, (thick + MiddleHigh) * side, 0f, (thick + MiddleHigh) * side, outward, paint);
            var size = new Vector3(HandleWide, HandleHigh, MathF.Min(HandleLong, lid.Width * 0.4f));
            if (!lid.IsDoor) size = new Vector3(size.Z, size.Y, size.X);
            Box(data, new Vector3(0f, (thick + MiddleHigh + HandleHigh * 0.5f) * side, lid.Length * 0.5f * HandleAt), size, HullShellMesh.Uv1(HandlePaint, slots));
        }
        for (int i = 0; i < around.Count; i++)
        {
            Vector3 a = around[i], b = around[(i + 1) % around.Count], high = Vector3.UnitY * thick;
            Facing(data, a + high, b + high, b - high, a - high, a + b, paint);
        }
        return data;
    }

    private static void Ring(CraftMeshData data, List<Vector3> around, float from, float fromHigh, float to, float toHigh, Vector3 outward, Vector2 paint)
    {
        for (int i = 0; i < around.Count; i++)
        {
            Vector3 a = around[i], b = around[(i + 1) % around.Count];
            Facing(data, a * from + Vector3.UnitY * fromHigh, b * from + Vector3.UnitY * fromHigh, b * to + Vector3.UnitY * toHigh, a * to + Vector3.UnitY * toHigh, outward, paint);
        }
    }

    private static void Box(CraftMeshData data, Vector3 at, Vector3 size, Vector2 paint)
    {
        var half = size * 0.5f;
        for (int axis = 0; axis < 3; axis++)
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 n = Vector3.Zero, u = Vector3.Zero, v = Vector3.Zero;
                n[axis] = half[axis] * side;
                u[(axis + 1) % 3] = half[(axis + 1) % 3];
                v[(axis + 2) % 3] = half[(axis + 2) % 3];
                Facing(data, at + n - u - v, at + n + u - v, at + n + u + v, at + n - u + v, n, paint);
            }
    }

    /// <summary>A quad that is seen from where <paramref name="toward"/> points.</summary>
    private static void Facing(CraftMeshData data, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 toward, Vector2 paint)
    {
        var normal = Vector3.Cross(b - a, c - a) + Vector3.Cross(c - a, d - a);
        if (normal.LengthSquared() < 1e-14f) return;
        normal = Vector3.Normalize(normal);
        if (Vector3.Dot(normal, toward) < 0f) ((b, d), normal) = ((d, b), -normal);
        HullShellMesh.Quad(data, a, b, c, d, normal, Vector4.One, paint, 1f);
    }
}

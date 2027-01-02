using System.Numerics;

namespace Asswipe.Shared.Nature;

/// <param name="Wind">How much it sways with the whole plant, how much it flutters on its own, and how much light gets to it.</param>
/// <param name="Pivot">Alan Wake 2–style hierarchical GPU bone-wind pivot: xyz = local branch/vine socket in plant space, w = local branch flex weight [0..1].</param>
/// <param name="Phase">Per-branch/vine independent phase [0..1] so limbs whip out of sync.</param>
public readonly record struct PlantVertex(Vector3 Position, Vector3 Normal, Vector2 UV, Vector3 Wind, Vector4 Pivot = default, float Phase = 0f);

/// <summary>The triangles of one material of a plant.</summary>
public sealed class PlantMesh
{
    public readonly List<PlantVertex> Vertices = [];
    public readonly List<uint> Indices = [];

    /// <summary>Optional per-vertex deformation, AO, and floater normal-transfer hook for <see cref="Tube"/>.</summary>
    public delegate (Vector3 Pos, float Ao, Vector3 FloaterNormal, float NormalBlend) TubeDeformer(
        float alongFrac, float angleRad, Vector3 center, Vector3 radialOut, Vector3 basePos);

    /// <summary>A round (or organically fluted / floater-blended) stem along a line of points.</summary>
    /// <param name="around">How often the texture goes around it.</param>
    public void Tube(
        IReadOnlyList<Vector3> line,
        IReadOnlyList<float> radii,
        int sides,
        float around,
        Func<Vector3, float> sway,
        Vector3 pivot = default,
        float branchFlex = 0f,
        float phase = 0f,
        TubeDeformer? deform = null)
    {
        if (line.Count < 2) return;
        int start = Vertices.Count;
        int startIdx = Indices.Count;
        var along = Direction(line, 0);
        var side = Across(along);
        float length = 0f, tile = around / (MathF.Tau * MathF.Max(0.001f, radii[0]));
        int ringCount = line.Count;
        int ringStride = sides + 1;
        Vector3[]? targetNormals = deform != null ? new Vector3[ringCount * ringStride + 1] : null;
        float[]? targetBlends = deform != null ? new float[ringCount * ringStride + 1] : null;

        for (int i = 0; i < ringCount; i++)
        {
            // The ring turns along with the line, so that it doesn't twist.
            var next = Direction(line, i);
            side = Vector3.Normalize(Turned(side, along, next));
            along = next;
            var other = Vector3.Cross(along, side);
            if (i > 0) length += (line[i] - line[i - 1]).Length();
            float frac = i / (float)(ringCount - 1);
            var piv = new Vector4(pivot, branchFlex * frac * frac);
            for (int k = 0; k <= sides; k++)
            {
                float angle = MathF.Tau * k / sides;
                var (sin, cos) = MathF.SinCos(angle);
                var out_ = side * cos + other * sin;
                var pos = line[i] + out_ * radii[i];
                float ao = 1f;
                if (deform != null)
                {
                    var d = deform(frac, angle, line[i], out_, pos);
                    pos = d.Pos;
                    ao = Math.Clamp(d.Ao, 0.25f, 1.15f);
                    int localIdx = i * ringStride + k;
                    targetNormals![localIdx] = d.FloaterNormal;
                    targetBlends![localIdx] = Math.Clamp(d.NormalBlend, 0f, 1f);
                }
                Vertices.Add(new PlantVertex(pos, out_, new Vector2(around * k / sides, length * tile), new Vector3(sway(pos), 0f, ao), piv, phase));
            }
        }
        uint ring = (uint)ringStride;
        for (uint i = 0; i < ringCount - 1; i++)
            for (uint k = 0; k < sides; k++)
            {
                uint a = (uint)start + i * ring + k;
                Indices.AddRange([a, a + 1, a + ring + 1, a, a + ring + 1, a + ring]);
            }
        // The end is closed cleanly.
        uint last = (uint)start + (uint)(ringCount - 1) * ring, tip = (uint)Vertices.Count;
        var tipPos = line[^1] + along * radii[^1] * 0.5f;
        float tipAo = 1f;
        if (deform != null)
        {
            var d = deform(1f, 0f, line[^1], along, tipPos);
            tipPos = d.Pos;
            tipAo = Math.Clamp(d.Ao, 0.25f, 1.15f);
            targetNormals![^1] = d.FloaterNormal;
            targetBlends![^1] = Math.Clamp(d.NormalBlend, 0f, 1f);
        }
        Vertices.Add(new PlantVertex(tipPos, along, new Vector2(0.5f, length * tile), new Vector3(sway(tipPos), 0f, tipAo), new Vector4(pivot, branchFlex), phase));
        for (uint k = 0; k < sides; k++) Indices.AddRange([last + k, last + k + 1, tip]);

        if (deform != null)
        {
            int vertCount = Vertices.Count - start;
            var acc = new Vector3[vertCount];
            for (int i = startIdx; i + 2 < Indices.Count; i += 3)
            {
                int ia = (int)Indices[i] - start;
                int ib = (int)Indices[i + 1] - start;
                int ic = (int)Indices[i + 2] - start;
                var n = Vector3.Cross(Vertices[start + ib].Position - Vertices[start + ia].Position, Vertices[start + ic].Position - Vertices[start + ia].Position);
                acc[ia] += n;
                acc[ib] += n;
                acc[ic] += n;
            }
            // Weld circumferential seam normals (k == 0 and k == sides share the same ring point)
            for (int r = 0; r < ringCount; r++)
            {
                int i0 = r * ringStride;
                int i1 = i0 + sides;
                var seam = acc[i0] + acc[i1];
                acc[i0] = acc[i1] = seam;
            }
            // Apply smooth recomputed normals + floater normal-transfer blending!
            for (int i = 0; i < vertCount; i++)
            {
                var v = Vertices[start + i];
                var smooth = acc[i].LengthSquared() > 1e-12f ? Vector3.Normalize(acc[i]) : v.Normal;
                float blend = targetBlends![i];
                if (blend > 1e-4f && targetNormals![i].LengthSquared() > 1e-8f)
                {
                    var target = Vector3.Normalize(targetNormals[i]);
                    var mixed = Vector3.Lerp(smooth, target, blend);
                    smooth = mixed.LengthSquared() > 1e-8f ? Vector3.Normalize(mixed) : target;
                }
                Vertices[start + i] = v with { Normal = smooth };
            }
        }
    }

    /// <summary>Sticks a leaf or petal on, bent along its length.</summary>
    /// <param name="along">Where it points from its foot.</param>
    /// <param name="face">What its upper side faces, square to <paramref name="along"/>.</param>
    /// <param name="bend">How far (radians) it has turned away from <paramref name="face"/> at its tip.</param>
    public void Stick(PlantPiece piece, Vector3 foot, Vector3 along, Vector3 face, float length, float width, float bend, float fold, float sway, float flutter, Vector3 pivot = default, float branchFlex = 0f, float phase = 0f)
    {
        int start = Vertices.Count;
        var side = Vector3.Cross(along, face);
        Span<Vector3> at = piece.Points.Length <= 512 ? stackalloc Vector3[piece.Points.Length] : new Vector3[piece.Points.Length];
        Span<Vector3> normals = piece.Points.Length <= 512 ? stackalloc Vector3[piece.Points.Length] : new Vector3[piece.Points.Length];
        normals.Clear();
        for (int i = 0; i < at.Length; i++)
        {
            var p = piece.Points[i];
            float turn = bend * p.Y;
            var (sin, cos) = MathF.SinCos(turn);
            var (on, down) = MathF.Abs(bend) < 0.01f ? (p.Y, 0f) : (sin / bend, (1f - cos) / bend);
            at[i] = foot + (along * on - face * down) * length + side * (p.X * width) + (face * cos + along * sin) * ((p.Z + fold * MathF.Abs(p.X)) * width);
        }
        for (int i = 0; i + 2 < piece.Triangles.Length; i += 3)
        {
            var (a, b, c) = (piece.Triangles[i], piece.Triangles[i + 1], piece.Triangles[i + 2]);
            var n = Vector3.Cross(at[b] - at[a], at[c] - at[a]);
            (normals[a], normals[b], normals[c]) = (normals[a] + n, normals[b] + n, normals[c] + n);
            Indices.AddRange([(uint)(start + a), (uint)(start + b), (uint)(start + c)]);
        }
        var piv = new Vector4(pivot, branchFlex);
        for (int i = 0; i < at.Length; i++)
        {
            var p = piece.Points[i];
            var n = normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : face;
            Vertices.Add(new PlantVertex(at[i], n, new Vector2(p.X + 0.5f, p.Y), new Vector3(sway, flutter * p.Y, 1f), piv, phase));
        }
    }

    /// <summary>A ball.</summary>
    public void Ball(Vector3 middle, float radius, float sway, Vector3 pivot = default, float branchFlex = 0f, float phase = 0f)
    {
        const int Rows = 5, Around = 8;
        uint start = (uint)Vertices.Count;
        var piv = new Vector4(pivot, branchFlex);
        for (int i = 0; i <= Rows; i++)
            for (int k = 0; k <= Around; k++)
            {
                var (up, flat) = MathF.SinCos(MathF.PI * (i / (float)Rows - 0.5f));
                var (sin, cos) = MathF.SinCos(MathF.Tau * k / Around);
                var n = new Vector3(flat * cos, up, -flat * sin);
                Vertices.Add(new PlantVertex(middle + n * radius, n, new Vector2(k / (float)Around, i / (float)Rows), new Vector3(sway, 0f, 1f), piv, phase));
            }
        for (uint i = 0; i < Rows; i++)
            for (uint k = 0; k < Around; k++)
            {
                uint a = start + i * (Around + 1) + k, b = a + Around + 1;
                Indices.AddRange([a, a + 1, b + 1, a, b + 1, b]);
            }
    }

    /// <summary>Some direction square to <paramref name="v"/>.</summary>
    public static Vector3 Across(Vector3 v) => Vector3.Normalize(Vector3.Cross(MathF.Abs(v.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY, v));

    public static Vector3 Direction(IReadOnlyList<Vector3> line, int i)
    {
        var d = line[Math.Min(i + 1, line.Count - 1)] - line[Math.Max(i - 1, 0)];
        return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY;
    }

    private static Vector3 Turned(Vector3 v, Vector3 from, Vector3 to)
    {
        // Parallel-transport frame along tight vine spirals so sharp bends don't snap or pinch the tube!
        float dot = Vector3.Dot(from, to);
        if (dot > -0.999f && dot < 0.99999f)
        {
            var rot = Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1f + dot));
            v = Vector3.Transform(v, rot);
        }
        v -= to * Vector3.Dot(v, to);
        return v.LengthSquared() > 1e-8f ? v : Across(to);
    }
}

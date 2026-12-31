using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Graphics.Procedural;

/// <summary>
/// True 3D SDF Metaball iso-surface mesh generator using watertight Marching Tetrahedra.
/// Evaluates smooth-min blended spheres (<see cref="WeaponSeamWelder.SmoothMin"/>) on a 3D grid,
/// extracts the zero-level iso-surface with analytical SDF gradient normals (or flat faceted normals
/// for <see cref="ShellSpineStyle.Machined"/>), and returns <see cref="Vertex"/>/<c>uint[]</c> buffers
/// ready for <c>VulkanMeshManager.UploadDynamicMesh</c>.
/// </summary>
public static class MetaballMeshBuilder
{
    public readonly record struct Ball(Vector3 Center, Vector3 Radii)
    {
        public Ball(Vector3 center, float radius) : this(center, new Vector3(radius)) { }
    }

    // 6 tetrahedra decomposing a unit cube (0..7 corner indices)
    private static readonly int[][] CubeTets =
    [
        [0, 5, 1, 6],
        [0, 1, 2, 6],
        [0, 2, 3, 6],
        [0, 3, 7, 6],
        [0, 7, 4, 6],
        [0, 4, 5, 6]
    ];

    private static readonly Vector3[] CornerOffsets =
    [
        new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0),
        new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)
    ];

    /// <summary>Builds a watertight triangulated metaball mesh blending <paramref name="balls"/> with smooth-min <paramref name="blendK"/>.</summary>
    public static (Vertex[] Vertices, uint[] Indices) Build(
        ReadOnlySpan<Ball> balls,
        float blendK,
        Vector4 color,
        bool flatShaded = false,
        int resolution = 18)
    {
        if (balls.Length == 0) return (Array.Empty<Vertex>(), Array.Empty<uint>());

        // Compute tight bounding box around all metaballs + blend margin
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        float margin = MathF.Max(0.01f, blendK * 0.75f);
        for (int i = 0; i < balls.Length; i++)
        {
            Vector3 r = balls[i].Radii + new Vector3(margin);
            min = Vector3.Min(min, balls[i].Center - r);
            max = Vector3.Max(max, balls[i].Center + r);
        }

        Vector3 span = Vector3.Max(max - min, new Vector3(0.02f));
        float maxAxis = MathF.Max(span.X, MathF.Max(span.Y, span.Z));
        float cell = maxAxis / Math.Clamp(resolution, 10, 28);
        int nx = Math.Clamp((int)MathF.Ceiling(span.X / cell) + 2, 6, 32);
        int ny = Math.Clamp((int)MathF.Ceiling(span.Y / cell) + 2, 6, 32);
        int nz = Math.Clamp((int)MathF.Ceiling(span.Z / cell) + 2, 6, 32);
        Vector3 origin = min - new Vector3(cell);

        // Evaluate scalar SDF field on grid
        int strideY = nx + 1;
        int strideZ = (nx + 1) * (ny + 1);
        var field = new float[(nx + 1) * (ny + 1) * (nz + 1)];

        for (int z = 0; z <= nz; z++)
        {
            float wz = origin.Z + z * cell;
            for (int y = 0; y <= ny; y++)
            {
                float wy = origin.Y + y * cell;
                int row = z * strideZ + y * strideY;
                for (int x = 0; x <= nx; x++)
                {
                    Vector3 p = new(origin.X + x * cell, wy, wz);
                    field[row + x] = EvalSdf(p, balls, blendK);
                }
            }
        }

        var verts = new List<Vertex>(2048);
        var indices = new List<uint>(4096);
        Span<Vector3> cp = stackalloc Vector3[8];
        Span<float> cv = stackalloc float[8];

        for (int z = 0; z < nz; z++)
        {
            for (int y = 0; y < ny; y++)
            {
                for (int x = 0; x < nx; x++)
                {
                    int idx0 = z * strideZ + y * strideY + x;
                    cv[0] = field[idx0];
                    cv[1] = field[idx0 + 1];
                    cv[2] = field[idx0 + strideY + 1];
                    cv[3] = field[idx0 + strideY];
                    cv[4] = field[idx0 + strideZ];
                    cv[5] = field[idx0 + strideZ + 1];
                    cv[6] = field[idx0 + strideZ + strideY + 1];
                    cv[7] = field[idx0 + strideZ + strideY];

                    // Quick reject cells entirely inside or outside the iso-surface
                    bool anyIn = false, anyOut = false;
                    for (int c = 0; c < 8; c++) { if (cv[c] < 0f) anyIn = true; else anyOut = true; }
                    if (!anyIn || !anyOut) continue;

                    Vector3 cellBase = origin + new Vector3(x * cell, y * cell, z * cell);
                    for (int c = 0; c < 8; c++) cp[c] = cellBase + CornerOffsets[c] * cell;

                    for (int t = 0; t < 6; t++)
                    {
                        var tet = CubeTets[t];
                        PolygonizeTet(
                            cp[tet[0]], cp[tet[1]], cp[tet[2]], cp[tet[3]],
                            cv[tet[0]], cv[tet[1]], cv[tet[2]], cv[tet[3]],
                            balls, blendK, color, flatShaded, verts, indices);
                    }
                }
            }
        }

        return (verts.ToArray(), indices.ToArray());
    }

    private static float EvalSdf(Vector3 p, ReadOnlySpan<Ball> balls, float k)
    {
        float d = EvalBallSdf(p, balls[0]);
        for (int i = 1; i < balls.Length; i++)
        {
            float di = EvalBallSdf(p, balls[i]);
            d = WeaponSeamWelder.SmoothMin(d, di, k);
        }
        return d;
    }

    private static float EvalBallSdf(Vector3 p, in Ball b)
    {
        Vector3 r = Vector3.Max(b.Radii, new Vector3(0.002f));
        // Fast exact path for spherical metaballs
        if (MathF.Abs(r.X - r.Y) < 1e-4f && MathF.Abs(r.Y - r.Z) < 1e-4f)
            return Vector3.Distance(p, b.Center) - r.X;

        // Smooth ellipsoid SDF (Inigo Quilez sdEllipsoid) for XYZ-scaled metaballs
        Vector3 q = p - b.Center;
        float k0 = (q / r).Length();
        if (k0 < 1e-6f) return -MathF.Min(r.X, MathF.Min(r.Y, r.Z));
        float k1 = (q / (r * r)).Length();
        return k0 * (k0 - 1f) / MathF.Max(1e-6f, k1);
    }

    private static Vector3 EvalNormal(Vector3 p, ReadOnlySpan<Ball> balls, float k)
    {
        const float eps = 0.002f;
        float gx = EvalSdf(p + new Vector3(eps, 0, 0), balls, k) - EvalSdf(p - new Vector3(eps, 0, 0), balls, k);
        float gy = EvalSdf(p + new Vector3(0, eps, 0), balls, k) - EvalSdf(p - new Vector3(0, eps, 0), balls, k);
        float gz = EvalSdf(p + new Vector3(0, 0, eps), balls, k) - EvalSdf(p - new Vector3(0, 0, eps), balls, k);
        Vector3 g = new(gx, gy, gz);
        return g.LengthSquared() > 1e-10f ? Vector3.Normalize(g) : Vector3.UnitY;
    }

    private static Vector3 Interp(Vector3 p0, Vector3 p1, float v0, float v1)
    {
        float denom = v1 - v0;
        float t = MathF.Abs(denom) > 1e-6f ? Math.Clamp(-v0 / denom, 0f, 1f) : 0.5f;
        return Vector3.Lerp(p0, p1, t);
    }

    private static void PolygonizeTet(
        Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
        float v0, float v1, float v2, float v3,
        ReadOnlySpan<Ball> balls, float k, Vector4 color, bool flatShaded,
        List<Vertex> verts, List<uint> indices)
    {
        Span<Vector3> insideP = stackalloc Vector3[4];
        Span<float> insideV = stackalloc float[4];
        Span<Vector3> outsideP = stackalloc Vector3[4];
        Span<float> outsideV = stackalloc float[4];
        int nIn = 0, nOut = 0;

        if (v0 < 0f) { insideP[nIn] = p0; insideV[nIn++] = v0; } else { outsideP[nOut] = p0; outsideV[nOut++] = v0; }
        if (v1 < 0f) { insideP[nIn] = p1; insideV[nIn++] = v1; } else { outsideP[nOut] = p1; outsideV[nOut++] = v1; }
        if (v2 < 0f) { insideP[nIn] = p2; insideV[nIn++] = v2; } else { outsideP[nOut] = p2; outsideV[nOut++] = v2; }
        if (v3 < 0f) { insideP[nIn] = p3; insideV[nIn++] = v3; } else { outsideP[nOut] = p3; outsideV[nOut++] = v3; }

        if (nIn == 0 || nOut == 0) return;

        if (nIn == 1)
        {
            Vector3 a = Interp(insideP[0], outsideP[0], insideV[0], outsideV[0]);
            Vector3 b = Interp(insideP[0], outsideP[1], insideV[0], outsideV[1]);
            Vector3 c = Interp(insideP[0], outsideP[2], insideV[0], outsideV[2]);
            EmitTri(a, b, c, balls, k, color, flatShaded, verts, indices);
        }
        else if (nOut == 1)
        {
            Vector3 a = Interp(insideP[0], outsideP[0], insideV[0], outsideV[0]);
            Vector3 b = Interp(insideP[1], outsideP[0], insideV[1], outsideV[0]);
            Vector3 c = Interp(insideP[2], outsideP[0], insideV[2], outsideV[0]);
            EmitTri(a, b, c, balls, k, color, flatShaded, verts, indices);
        }
        else // nIn == 2, nOut == 2 -> quad split into 2 tris
        {
            Vector3 a = Interp(insideP[0], outsideP[0], insideV[0], outsideV[0]);
            Vector3 b = Interp(insideP[0], outsideP[1], insideV[0], outsideV[1]);
            Vector3 c = Interp(insideP[1], outsideP[1], insideV[1], outsideV[1]);
            Vector3 d = Interp(insideP[1], outsideP[0], insideV[1], outsideV[0]);
            EmitTri(a, b, c, balls, k, color, flatShaded, verts, indices);
            EmitTri(a, c, d, balls, k, color, flatShaded, verts, indices);
        }
    }

    private static void EmitTri(
        Vector3 a, Vector3 b, Vector3 c,
        ReadOnlySpan<Ball> balls, float k, Vector4 color, bool flatShaded,
        List<Vertex> verts, List<uint> indices)
    {
        Vector3 faceN = Vector3.Cross(b - a, c - a);
        if (faceN.LengthSquared() < 1e-10f) return;
        faceN = Vector3.Normalize(faceN);

        // Enforce outward winding against analytical SDF gradient at triangle centroid
        Vector3 grad = EvalNormal((a + b + c) / 3f, balls, k);
        if (Vector3.Dot(faceN, grad) < 0f)
        {
            (b, c) = (c, b);
            faceN = -faceN;
        }

        uint start = (uint)verts.Count;
        Vector3 na = flatShaded ? faceN : EvalNormal(a, balls, k);
        Vector3 nb = flatShaded ? faceN : EvalNormal(b, balls, k);
        Vector3 nc = flatShaded ? faceN : EvalNormal(c, balls, k);

        verts.Add(new Vertex { Position = a, Normal = na, UV = new(a.X, a.Z), Color = color });
        verts.Add(new Vertex { Position = b, Normal = nb, UV = new(b.X, b.Z), Color = color });
        verts.Add(new Vertex { Position = c, Normal = nc, UV = new(c.X, c.Z), Color = color });
        indices.Add(start);
        indices.Add(start + 1);
        indices.Add(start + 2);
    }
}
